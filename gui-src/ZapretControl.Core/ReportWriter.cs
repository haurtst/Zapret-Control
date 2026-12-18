using System.Globalization;
using System.Text;

namespace ZapretControl.Core;

/// <summary>Сохраняет отчёт в формате, совместимом с utils/test zapret.ps1.</summary>
public static class ReportWriter
{
    public static TestReport Save(
        string resultsDirectory,
        IReadOnlyList<StrategyTestResult> results,
        IReadOnlyList<TestTarget> targets,
        DateTime? timestamp = null)
    {
        Directory.CreateDirectory(resultsDirectory);
        var time = timestamp ?? DateTime.Now;
        var path = BuildUniquePath(resultsDirectory, time);
        var best = ComputeBestStrategy(results);

        foreach (var result in results)
        {
            result.TestedAt = time;
            result.ReportFilePath = path;
        }

        var lines = new List<string>();
        foreach (var result in results)
        {
            lines.Add($"Config: {result.StrategyFileName} (Type: standard)");
            if (!string.IsNullOrWhiteSpace(result.LaunchError))
            {
                lines.Add("  Error: " + SingleLine(result.LaunchError));
            }
            else
            {
                foreach (var target in targets)
                {
                    var targetResult = result.Targets.FirstOrDefault(t => t.TargetKey.Equals(target.Key, StringComparison.OrdinalIgnoreCase));
                    if (targetResult == null)
                    {
                        continue;
                    }

                    var tokens = string.Join(" ", targetResult.Checks.Select(c => $"{c.Protocol}:{c.Outcome}"));
                    lines.Add($"  {target.Key} : {tokens} | Ping: {targetResult.PingText}");
                }
            }

            lines.Add(string.Empty);
        }

        lines.Add("=== ANALYTICS ===");
        var scored = results.Where(r => string.IsNullOrWhiteSpace(r.LaunchError) && r.UrlChecks > 0).ToList();
        var width = scored.Count == 0
            ? 0
            : scored.Max(r => r.StrategyFileName.Length);
        foreach (var result in scored)
        {
            lines.Add(string.Format(
                CultureInfo.InvariantCulture,
                "{0} : HTTP OK: {1,3}, ERR: {2,3}, UNSUP: {3,3}, Ping OK: {4,3}, Fail: {5,3}",
                result.StrategyFileName.PadRight(width),
                result.HttpOk,
                result.HttpError,
                result.HttpUnsupported,
                result.PingOk,
                result.PingFail));
        }

        lines.Add("Best strategy: " + (best ?? "—"));
        File.WriteAllText(path, string.Join(Environment.NewLine, lines), new UTF8Encoding(false));

        return new TestReport
        {
            FilePath = path,
            FileName = Path.GetFileName(path),
            Timestamp = time,
            Results = results.ToList(),
            BestStrategyFileName = best
        };
    }

    public static string? ComputeBestStrategy(IReadOnlyList<StrategyTestResult> results)
    {
        string? best = null;
        var bestOk = -1;
        var bestPing = -1;
        foreach (var result in results)
        {
            if (!string.IsNullOrWhiteSpace(result.LaunchError) || result.UrlChecks == 0)
            {
                continue;
            }

            if (result.HttpOk > bestOk || (result.HttpOk == bestOk && result.PingOk > bestPing))
            {
                best = result.StrategyFileName;
                bestOk = result.HttpOk;
                bestPing = result.PingOk;
            }
        }

        return best;
    }

    private static string BuildUniquePath(string directory, DateTime timestamp)
    {
        var stem = "test_results_" + timestamp.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        var path = Path.Combine(directory, stem + ".txt");
        var suffix = 2;
        while (File.Exists(path))
        {
            path = Path.Combine(directory, $"{stem}_{suffix}.txt");
            suffix++;
        }

        return path;
    }

    private static string SingleLine(string text)
    {
        return text.Replace('\r', ' ').Replace('\n', ' ').Trim();
    }
}
