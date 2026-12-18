using System.Diagnostics;
using System.Text;

namespace ZapretControl.Core;

public sealed class ZapretStartException : Exception
{
    public ZapretStartException(string message, string? details = null, int? exitCode = null)
        : base(message)
    {
        Details = details;
        ExitCode = exitCode;
    }

    public string? Details { get; }
    public int? ExitCode { get; }
}

/// <summary>Запущенный winws.exe с перехватом вывода и скрытой консолью.</summary>
public sealed class WinwsProcess : IDisposable
{
    private readonly Process _process;
    private readonly string _executableName;
    private readonly StringBuilder _stdout = new();
    private readonly StringBuilder _stderr = new();
    private readonly object _sync = new();
    private bool _disposed;

    private WinwsProcess(Process process, string executableName, Action<string>? log)
    {
        _process = process;
        _executableName = executableName;
        _process.OutputDataReceived += (_, e) => Append(e.Data, false, log);
        _process.ErrorDataReceived += (_, e) => Append(e.Data, true, log);
        _process.Exited += (_, _) =>
        {
            int code;
            try
            {
                code = _process.ExitCode;
            }
            catch
            {
                code = -1;
            }

            try
            {
                Exited?.Invoke(this, code);
            }
            catch
            {
                // Исключение в подписчике не должно ронять фоновый поток процесса.
            }
        };
    }

    public event Action<string>? LogReceived;
    public event Action<WinwsProcess, int>? Exited;

    public int Id
    {
        get
        {
            try
            {
                return _process.Id;
            }
            catch
            {
                return 0;
            }
        }
    }

    public bool HasExited
    {
        get
        {
            try
            {
                return _process.HasExited;
            }
            catch
            {
                return true;
            }
        }
    }

    public int ExitCode
    {
        get
        {
            try
            {
                return _process.ExitCode;
            }
            catch
            {
                return -1;
            }
        }
    }

    public string OutputTail
    {
        get
        {
            lock (_sync)
            {
                return _stdout.ToString();
            }
        }
    }

    public string ErrorTail
    {
        get
        {
            lock (_sync)
            {
                return _stderr.ToString();
            }
        }
    }

    public static WinwsProcess Start(Strategy strategy, Action<Process>? configureProcess = null, Action<string>? log = null)
    {
        var executableName = string.IsNullOrWhiteSpace(strategy.ExecutableName) ? "winws.exe" : strategy.ExecutableName;
        var executable = Path.Combine(strategy.WorkingDirectory, executableName);
        if (!File.Exists(executable))
        {
            throw new FileNotFoundException($"Не найден bin\\{executableName}. Проверьте целостность сборки zapret.", executable);
        }

        if (!string.IsNullOrWhiteSpace(strategy.ParseWarning))
        {
            throw new InvalidOperationException("Не удалось подготовить аргументы способа: " + strategy.ParseWarning);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            Arguments = strategy.Arguments,
            WorkingDirectory = strategy.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var wrapper = new WinwsProcess(process, executableName, log);
        try
        {
            if (!process.Start())
            {
                throw new ZapretStartException($"Не удалось запустить {executableName}.");
            }

            configureProcess?.Invoke(process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return wrapper;
        }
        catch (Exception ex) when (ex is not ZapretStartException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }

            process.Dispose();
            throw new ZapretStartException($"Не удалось запустить {executableName}: " + ex.Message, ex.ToString(), null);
        }
    }

    public async Task WaitUntilReadyAsync(CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < 1200)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (HasExited)
            {
                throw new ZapretStartException($" {_executableName} завершился сразу после запуска (код {ExitCode}).".TrimStart(), BuildDetails(), ExitCode);
            }

            await Task.Delay(120, cancellationToken).ConfigureAwait(false);
        }

        if (HasExited)
        {
            throw new ZapretStartException($"{_executableName} завершился сразу после запуска (код {ExitCode}).", BuildDetails(), ExitCode);
        }
    }

    public async Task StopAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try
                {
                    await _process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(2000);
            }
        }
        catch
        {
        }

        _process.Dispose();
    }

    private string BuildDetails()
    {
        var text = (ErrorTail + "\n" + OutputTail).Trim();
        if (text.Length == 0)
        {
            return "winws.exe не вывел диагностических сообщений.";
        }

        return text.Length <= 1600 ? text : text[^1600..];
    }

    private static string DescribeExit(string prefix)
    {
        return prefix;
    }

    private void Append(string? line, bool isError, Action<string>? log)
    {
        if (line == null)
        {
            return;
        }

        lock (_sync)
        {
            var builder = isError ? _stderr : _stdout;
            builder.AppendLine(line);
            if (builder.Length > 16000)
            {
                builder.Remove(0, builder.Length - 12000);
            }
        }

        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        try
        {
            log?.Invoke(line);
            LogReceived?.Invoke(line);
        }
        catch
        {
        }
    }
}
