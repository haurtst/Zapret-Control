using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;

namespace ZapretControl.Core;

public sealed class TestProgress
{
    public int StrategyIndex { get; init; }
    public int StrategyCount { get; init; }
    public required string StrategyFileName { get; init; }
    /// <summary>starting, checking или completed.</summary>
    public required string Stage { get; init; }
    public int CompletedTargets { get; init; }
    public int TotalTargets { get; init; }
    public StrategyTestResult? CompletedResult { get; init; }
    public TimeSpan Elapsed { get; init; }
}

public sealed class TestEngineOptions
{
    public int CurlTimeoutSeconds { get; init; } = 4;
    public int MaxParallelTargets { get; init; } = Math.Clamp(Environment.ProcessorCount * 2, 8, 16);
    public string CurlExecutable { get; init; } = "curl.exe";
    public Action<Process>? ConfigureChildProcess { get; init; }
    public Action<string>? Log { get; init; }
}

public sealed class TestRunResult
{
    public required TestReport Report { get; init; }
    public required TimeSpan Duration { get; init; }
    public string? BestStrategyFileName => Report.BestStrategyFileName;
    public int FailedStrategies => Report.Results.Count(r => !string.IsNullOrWhiteSpace(r.LaunchError));
    public int TestedStrategies => Report.Results.Count;
}

/// <summary>
/// Нативный раннер стандартных проверок: запускает каждый способ, параллельно проверяет
/// цели через curl (HTTP/1.1, TLS 1.2, TLS 1.3) и ICMP, затем сохраняет отчёт.
/// </summary>
public sealed class TestEngine
{
    private static readonly (string Protocol, string[] Args)[] Protocols =
    {
        ("HTTP", new[] { "--http1.1" }),
        ("TLS1.2", new[] { "--tlsv1.2", "--tls-max", "1.2" }),
        ("TLS1.3", new[] { "--tlsv1.3", "--tls-max", "1.3" })
    };

    private static readonly Regex SslRegex = new(
        @"Could not resolve host|certificate|SSL certificate problem|self[- ]?signed|certificate verify failed|unable to get local issuer|certificate is not yet valid|certificate has expired|SEC_E_NO_CREDENTIALS",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex UnsupportedRegex = new(
        @"does not support|not supported|protocol\s+'?.+'?\s+not\s+supported|unsupported protocol|TLS.*not supported|Unrecognized option|Unknown option|unsupported option|unsupported feature",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ErrorImportantRegex = new(@"curl:\s*\((\d+)\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private readonly string _resultsDirectory;

    public TestEngine(string resultsDirectory)
    {
        _resultsDirectory = resultsDirectory;
    }

    public async Task<TestRunResult> RunAsync(
        IReadOnlyList<Strategy> strategies,
        IReadOnlyList<TestTarget> targets,
        TestEngineOptions options,
        IProgress<TestProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (strategies.Count == 0)
        {
            throw new ArgumentException("Нет способов для проверки.", nameof(strategies));
        }

        if (targets.Count == 0)
        {
            throw new ArgumentException("Не найдено ни одной цели в utils\\targets.txt.", nameof(targets));
        }

        var totalWatch = Stopwatch.StartNew();
        var completed = new List<StrategyTestResult>();
        for (var i = 0; i < strategies.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var strategy = strategies[i];
            var index = i + 1;
            progress?.Report(new TestProgress
            {
                StrategyIndex = index,
                StrategyCount = strategies.Count,
                StrategyFileName = strategy.FileName,
                Stage = "starting",
                TotalTargets = targets.Count,
                Elapsed = totalWatch.Elapsed
            });

            WinwsProcess? process = null;
            StrategyTestResult result;
            try
            {
                process = WinwsProcess.Start(strategy, options.ConfigureChildProcess, options.Log);
                await process.WaitUntilReadyAsync(cancellationToken).ConfigureAwait(false);
                options.Log?.Invoke($"[winws] {strategy.DisplayName}: запущен, PID {process.Id}");

                var targetResults = await ProbeAllAsync(
                    strategy,
                    targets,
                    options,
                    index,
                    strategies.Count,
                    totalWatch,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                result = new StrategyTestResult
                {
                    StrategyFileName = strategy.FileName,
                    TestedAt = DateTime.Now,
                    Targets = targetResults
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ZapretStartException ex)
            {
                var message = ex.Message;
                if (!string.IsNullOrWhiteSpace(ex.Details))
                {
                    var details = ex.Details.Replace('\r', ' ').Replace('\n', ' ').Trim();
                    if (details.Length > 600)
                    {
                        details = details[^600..];
                    }

                    message += " " + details;
                }

                options.Log?.Invoke($"[ошибка] {strategy.DisplayName}: {message}");
                result = new StrategyTestResult
                {
                    StrategyFileName = strategy.FileName,
                    TestedAt = DateTime.Now,
                    LaunchError = message,
                    ErrorDetail = ex.Details
                };
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
            {
                var message = "Не удалось запустить winws.exe: " + ex.Message;
                options.Log?.Invoke($"[ошибка] {strategy.DisplayName}: {message}");
                result = new StrategyTestResult
                {
                    StrategyFileName = strategy.FileName,
                    TestedAt = DateTime.Now,
                    LaunchError = message,
                    ErrorDetail = ex.ToString()
                };
            }
            finally
            {
                if (process != null)
                {
                    await process.StopAsync().ConfigureAwait(false);
                    process.Dispose();
                }
            }

            completed.Add(result);
            progress?.Report(new TestProgress
            {
                StrategyIndex = index,
                StrategyCount = strategies.Count,
                StrategyFileName = strategy.FileName,
                Stage = "completed",
                CompletedTargets = targets.Count,
                TotalTargets = targets.Count,
                CompletedResult = result,
                Elapsed = totalWatch.Elapsed
            });
            options.Log?.Invoke(FormatCompleted(result));

            if (i < strategies.Count - 1)
            {
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }
        }

        totalWatch.Stop();
        var report = ReportWriter.Save(_resultsDirectory, completed, targets);
        return new TestRunResult
        {
            Report = report,
            Duration = totalWatch.Elapsed
        };
    }

    private static string FormatCompleted(StrategyTestResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.LaunchError))
        {
            return $"[тест] {result.StrategyFileName}: ошибка запуска";
        }

        return $"[тест] {result.StrategyFileName}: {result.HttpOk}/{result.UrlChecks} HTTP/TLS, ping {result.PingOk}/{result.PingTotal}";
    }

    private static async Task<List<TargetResult>> ProbeAllAsync(
        Strategy strategy,
        IReadOnlyList<TestTarget> targets,
        TestEngineOptions options,
        int strategyIndex,
        int strategyCount,
        Stopwatch totalWatch,
        IProgress<TestProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(Math.Max(1, options.MaxParallelTargets));
        var done = 0;
        var tasks = targets.Select(async target =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var result = await ProbeTargetAsync(target, options, cancellationToken).ConfigureAwait(false);
                var doneNow = Interlocked.Increment(ref done);
                progress?.Report(new TestProgress
                {
                    StrategyIndex = strategyIndex,
                    StrategyCount = strategyCount,
                    StrategyFileName = strategy.FileName,
                    Stage = "checking",
                    CompletedTargets = doneNow,
                    TotalTargets = targets.Count,
                    Elapsed = totalWatch.Elapsed
                });
                return result;
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return results.ToList();
    }

    private static async Task<TargetResult> ProbeTargetAsync(
        TestTarget target,
        TestEngineOptions options,
        CancellationToken cancellationToken)
    {
        var pingTask = ProbePingAsync(target.Host, cancellationToken);
        var checks = new List<HttpCheckResult>();
        if (!target.IsPingOnly && target.Url != null)
        {
            foreach (var protocol in Protocols)
            {
                cancellationToken.ThrowIfCancellationRequested();
                checks.Add(await ProbeHttpAsync(
                    protocol.Protocol,
                    protocol.Args,
                    target.Url,
                    options,
                    cancellationToken).ConfigureAwait(false));
            }
        }

        var pingText = await pingTask.ConfigureAwait(false);
        return new TargetResult
        {
            TargetKey = target.Key,
            Checks = checks,
            PingText = pingText
        };
    }

    private static async Task<string> ProbePingAsync(string host, CancellationToken cancellationToken)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, 1000).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return reply.Status == IPStatus.Success
                ? reply.RoundtripTime.ToString(CultureInfo.InvariantCulture) + " ms"
                : "Timeout";
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return "Timeout";
        }
    }

    private static async Task<HttpCheckResult> ProbeHttpAsync(
        string protocol,
        string[] protocolArgs,
        string url,
        TestEngineOptions options,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = options.CurlExecutable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        psi.ArgumentList.Add("-I");
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add("-m");
        psi.ArgumentList.Add(options.CurlTimeoutSeconds.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--connect-timeout");
        psi.ArgumentList.Add(Math.Min(2, options.CurlTimeoutSeconds).ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add("NUL");
        psi.ArgumentList.Add("-w");
        psi.ArgumentList.Add("%{http_code}");
        psi.ArgumentList.Add("--show-error");
        foreach (var arg in protocolArgs)
        {
            psi.ArgumentList.Add(arg);
        }

        psi.ArgumentList.Add(url);

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
            {
                return new HttpCheckResult { Protocol = protocol, Outcome = "ERROR", Detail = "curl.exe не запустился" };
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return new HttpCheckResult
            {
                Protocol = protocol,
                Outcome = "ERROR",
                Detail = "curl.exe недоступен: " + ex.Message
            };
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var hardTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        hardTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(8, options.CurlTimeoutSeconds * 3 + 2)));
        try
        {
            await process.WaitForExitAsync(hardTimeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }

                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new HttpCheckResult { Protocol = protocol, Outcome = "ERROR", Detail = "Таймаут проверки" };
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return Classify(protocol, process.ExitCode, stdout.Trim(), stderr.Trim());
    }

    public static HttpCheckResult Classify(string protocol, int exitCode, string stdout, string stderr)
    {
        if (SslRegex.IsMatch(stderr))
        {
            return new HttpCheckResult { Protocol = protocol, Outcome = "SSL", Detail = stderr };
        }

        if (exitCode == 35 || UnsupportedRegex.IsMatch(stderr))
        {
            return new HttpCheckResult { Protocol = protocol, Outcome = "UNSUP", Detail = stderr };
        }

        if (exitCode == 0)
        {
            return new HttpCheckResult { Protocol = protocol, Outcome = "OK", Detail = "HTTP " + stdout };
        }

        var code = ErrorImportantRegex.Match(stderr).Groups[1].Value;
        return new HttpCheckResult
        {
            Protocol = protocol,
            Outcome = "ERROR",
            Detail = (code.Length > 0 ? "curl (" + code + "): " : string.Empty) + stderr
        };
    }
}
