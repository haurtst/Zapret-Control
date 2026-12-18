using System.Globalization;
using System.Text.RegularExpressions;

namespace ZapretControl.Core;

/// <summary>Читает отчёты test zapret.ps1 и собственные отчёты приложения.</summary>
public static class ReportStore
{
    private static readonly Regex ConfigRegex = new(@"^Config:\s*(.+?)\s+\(Type:\s*([^)]+)\)\s*$", RegexOptions.Compiled);
    private static readonly Regex TargetRegex = new(@"^\s{2}([A-Za-z0-9_]+)\s*:\s*(.*?)\s*\|\s*Ping:\s*(.+?)\s*$", RegexOptions.Compiled);
    private static readonly Regex TokenRegex = new(@"(HTTP|TLS1\.2|TLS1\.3):\s*(OK|ERROR|SSL|UNSUP)\b", RegexOptions.Compiled);
    private static readonly Regex ErrorRegex = new(@"^\s{2}Error:\s*(.+?)\s*$", RegexOptions.Compiled);
    private static readonly Regex BestRegex = new(@"^Best strategy:\s*(.+?)\s*$", RegexOptions.Compiled);
    private static readonly Regex FileTimestampRegex = new(@"test_results_(\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2})", RegexOptions.Compiled);

    public static ReportSnapshot Load(string resultsDirectory)
    {
        if (string.IsNullOrWhiteSpace(resultsDirectory) || !Directory.Exists(resultsDirectory))
        {
            return new ReportSnapshot();
        }

        var reports = new List<TestReport>();
        foreach (var file in Directory.EnumerateFiles(resultsDirectory, "test_results_*.txt", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var text = File.ReadAllText(file);
                var report = Parse(text, file);
                if (report.Results.Count > 0)
                {
                    reports.Add(report);
                }
            }
            catch (IOException)
            {
                // Отчёт могли одновременно перезаписывать — пропускаем и попробуем при следующем обновлении.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        reports = reports
            .OrderByDescending(r => r.Timestamp)
            .ThenByDescending(r => r.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var latestByStrategy = new Dictionary<string, StrategyTestResult>(StringComparer.OrdinalIgnoreCase);
        foreach (var report in reports)
        {
            foreach (var result in report.Results)
            {
                if (!latestByStrategy.ContainsKey(result.StrategyFileName))
                {
                    latestByStrategy[result.StrategyFileName] = result;
                }
            }
        }

        return new ReportSnapshot
        {
            Reports = reports,
            LatestByStrategy = latestByStrategy
        };
    }

    public static TestReport Parse(string text, string filePath)
    {
        var fileName = Path.GetFileName(filePath);
        var timestamp = ReadTimestamp(fileName, filePath);
        var reportsResults = new List<StrategyTestResult>();
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        string? currentName = null;
        var currentIsStandard = false;
        List<TargetResult> targets = new();
        string? launchError = null;
        string? errorDetail = null;
        string? best = null;

        void Flush()
        {
            if (currentName == null || !currentIsStandard)
            {
                return;
            }

            if (targets.Count == 0 && launchError == null)
            {
                return;
            }

            reportsResults.Add(new StrategyTestResult
            {
                StrategyFileName = currentName,
                TestedAt = timestamp,
                ReportFilePath = filePath,
                Targets = targets,
                LaunchError = launchError,
                ErrorDetail = errorDetail
            });
        }

        foreach (var line in lines)
        {
            var config = ConfigRegex.Match(line);
            if (config.Success)
            {
                Flush();
                currentName = config.Groups[1].Value.Trim();
                currentIsStandard = config.Groups[2].Value.Trim().Equals("standard", StringComparison.OrdinalIgnoreCase);
                targets = new List<TargetResult>();
                launchError = null;
                errorDetail = null;
                continue;
            }

            var bestMatch = BestRegex.Match(line);
            if (bestMatch.Success)
            {
                best = bestMatch.Groups[1].Value.Trim();
                if (best.Length == 0 || best == "—")
                {
                    best = null;
                }

                continue;
            }

            if (currentName == null || !currentIsStandard)
            {
                continue;
            }

            var error = ErrorRegex.Match(line);
            if (error.Success)
            {
                launchError = error.Groups[1].Value.Trim();
                continue;
            }

            var target = TargetRegex.Match(line);
            if (!target.Success)
            {
                continue;
            }

            var checks = new List<HttpCheckResult>();
            foreach (Match token in TokenRegex.Matches(target.Groups[2].Value))
            {
                checks.Add(new HttpCheckResult
                {
                    Protocol = token.Groups[1].Value,
                    Outcome = token.Groups[2].Value.ToUpperInvariant()
                });
            }

            targets.Add(new TargetResult
            {
                TargetKey = target.Groups[1].Value,
                Checks = checks,
                PingText = target.Groups[3].Value.Trim()
            });
        }

        Flush();
        return new TestReport
        {
            FilePath = filePath,
            FileName = fileName,
            Timestamp = timestamp,
            Results = reportsResults,
            BestStrategyFileName = best
        };
    }

    private static DateTime ReadTimestamp(string fileName, string filePath)
    {
        var match = FileTimestampRegex.Match(fileName);
        if (match.Success && DateTime.TryParseExact(
                match.Groups[1].Value,
                "yyyy-MM-dd_HH-mm-ss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,
                out var parsed))
        {
            return parsed;
        }

        try
        {
            return File.GetLastWriteTime(filePath);
        }
        catch (IOException)
        {
            return DateTime.MinValue;
        }
    }
}
