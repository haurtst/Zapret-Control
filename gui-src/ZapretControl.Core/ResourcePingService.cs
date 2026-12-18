using System.Net.NetworkInformation;

namespace ZapretControl.Core;

public sealed class ResourcePingResult
{
    public required string TargetKey { get; init; }
    public required string Group { get; init; }
    public required string Host { get; init; }
    public required string DisplayName { get; init; }
    public int? AverageMs { get; init; }
    public int? MinMs { get; init; }
    public int ProbesSucceeded { get; init; }
    public int ProbesAttempted { get; init; }
    public DateTime CheckedAt { get; init; } = DateTime.Now;
    public bool Reachable => AverageMs.HasValue;
}

public sealed class PingProgress
{
    public required ResourcePingResult Result { get; init; }
    public int Completed { get; init; }
    public int Total { get; init; }
}

public enum PingQuality
{
    Unknown,
    Excellent,
    Good,
    High,
    Unreachable
}

/// <summary>Асинхронно измеряет ICMP-задержку до ресурсов из targets.txt.</summary>
public sealed class ResourcePingService
{
    private readonly Func<string, int, CancellationToken, Task<int?>> _probe;

    public ResourcePingService(Func<string, int, CancellationToken, Task<int?>>? probe = null)
    {
        _probe = probe ?? DefaultProbeAsync;
    }

    public static PingQuality Classify(int? averageMs)
    {
        if (!averageMs.HasValue)
        {
            return PingQuality.Unreachable;
        }

        return averageMs.Value switch
        {
            <= 60 => PingQuality.Excellent,
            <= 120 => PingQuality.Good,
            _ => PingQuality.High
        };
    }

    public static string DisplayName(TestTarget target)
    {
        if (target.IsPingOnly)
        {
            return target.Group.Equals("Google", StringComparison.OrdinalIgnoreCase) || target.Key.StartsWith("GoogleDNS", StringComparison.OrdinalIgnoreCase)
                ? "Google DNS " + target.Host
                : target.Key.StartsWith("CloudflareDNS", StringComparison.OrdinalIgnoreCase)
                    ? "Cloudflare DNS " + target.Host
                    : "DNS " + target.Host;
        }

        return target.PrettyName;
    }

    public async Task<IReadOnlyList<ResourcePingResult>> CheckAsync(
        IReadOnlyList<TestTarget> targets,
        int timeoutMs = 1500,
        int probesPerTarget = 2,
        int maxParallel = 8,
        IProgress<PingProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var results = new ResourcePingResult[targets.Count];
        using var gate = new SemaphoreSlim(Math.Max(1, maxParallel));
        var completed = 0;
        var tasks = new List<Task>(targets.Count);

        for (var i = 0; i < targets.Count; i++)
        {
            var index = i;
            var target = targets[i];
            tasks.Add(Task.Run(async () =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var successful = new List<int>();
                    var attempted = 0;
                    for (var probe = 0; probe < Math.Max(1, probesPerTarget); probe++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        attempted++;
                        try
                        {
                            var milliseconds = await _probe(target.Host, timeoutMs, cancellationToken).ConfigureAwait(false);
                            if (milliseconds.HasValue)
                            {
                                successful.Add(Math.Max(0, milliseconds.Value));
                            }
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch
                        {
                            // Один неудачный замер не прерывает проверку остальных ресурсов.
                        }
                    }

                    int? average = successful.Count > 0 ? (int)Math.Round(successful.Average()) : null;
                    int? min = successful.Count > 0 ? successful.Min() : null;
                    var result = new ResourcePingResult
                    {
                        TargetKey = target.Key,
                        Group = target.Group,
                        Host = target.Host,
                        DisplayName = DisplayName(target),
                        AverageMs = average,
                        MinMs = min,
                        ProbesSucceeded = successful.Count,
                        ProbesAttempted = attempted,
                        CheckedAt = DateTime.Now
                    };
                    results[index] = result;
                    var done = Interlocked.Increment(ref completed);
                    progress?.Report(new PingProgress { Result = result, Completed = done, Total = targets.Count });
                }
                finally
                {
                    gate.Release();
                }
            }, cancellationToken));
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results;
    }

    private static async Task<int?> DefaultProbeAsync(string host, int timeoutMs, CancellationToken cancellationToken)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, timeoutMs).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return reply.Status == IPStatus.Success ? (int)reply.RoundtripTime : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }
}
