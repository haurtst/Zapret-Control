using System.Globalization;
using System.Text.RegularExpressions;

namespace ZapretControl.Core;

public enum StrategyFamily
{
    Standard,
    Alt,
    Experimental,
    FakeTls,
    SimpleFake,
    Other
}

public enum StrategyHealth
{
    Untested,
    Works,
    AlmostWorks,
    Unstable,
    NotWorking,
    LaunchFailed
}

/// <summary>Один способ обхода, разобранный из BAT-файла.</summary>
public sealed class Strategy
{
    public required string FileName { get; init; }
    public required string FilePath { get; init; }
    public required string DisplayName { get; init; }
    public required StrategyFamily Family { get; init; }
    public required string FamilyLabel { get; init; }
    public required string Description { get; init; }
    public required bool IsNotRecommended { get; init; }
    public required bool IsExperimental { get; init; }
    public required int SortIndex { get; init; }
    public required string Arguments { get; init; }
    public required string ArgumentsTemplate { get; init; }
    public required string WorkingDirectory { get; init; }
    public string ExecutableName { get; init; } = "winws.exe";
    public required IReadOnlyList<string> DesyncMethods { get; init; }
    public required IReadOnlyList<string> Tags { get; init; }
    public required int SegmentCount { get; init; }
    public string? ParseWarning { get; init; }

    public string MethodsLine => DesyncMethods.Count == 0 ? "без dpi-desync" : string.Join(" · ", DesyncMethods);
}

public sealed class HttpCheckResult
{
    public required string Protocol { get; init; }
    /// <summary>OK, ERROR, SSL или UNSUP.</summary>
    public required string Outcome { get; init; }
    public string? Detail { get; init; }
    public bool IsOk => string.Equals(Outcome, "OK", StringComparison.OrdinalIgnoreCase);
    public bool IsUnsupported => string.Equals(Outcome, "UNSUP", StringComparison.OrdinalIgnoreCase);
}

public sealed class TargetResult
{
    public required string TargetKey { get; init; }
    public List<HttpCheckResult> Checks { get; init; } = new();
    public string PingText { get; init; } = "n/a";
    public string? Detail { get; init; }
    public bool HasHttp => Checks.Count > 0;
    public bool IsPingOk => !string.IsNullOrWhiteSpace(PingText)
                             && !PingText.Equals("Timeout", StringComparison.OrdinalIgnoreCase)
                             && !PingText.Equals("n/a", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Результат проверки одного способа по всем целям.</summary>
public sealed class StrategyTestResult
{
    public required string StrategyFileName { get; init; }
    public required DateTime TestedAt { get; set; }
    public string? ReportFilePath { get; set; }
    public List<TargetResult> Targets { get; init; } = new();
    public string? LaunchError { get; init; }
    public string? ErrorDetail { get; init; }

    public int UrlChecks => Targets.Sum(t => t.Checks.Count);
    public int HttpOk => Targets.Sum(t => t.Checks.Count(c => c.IsOk));
    public int HttpUnsupported => Targets.Sum(t => t.Checks.Count(c => c.IsUnsupported));
    public int HttpError => UrlChecks - HttpOk - HttpUnsupported;
    public int PingTotal => Targets.Count;
    public int PingOk => Targets.Count(t => t.IsPingOk);
    public int PingFail => PingTotal - PingOk;

    public StrategyHealth Health
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(LaunchError))
            {
                return StrategyHealth.LaunchFailed;
            }

            if (UrlChecks == 0)
            {
                return StrategyHealth.Untested;
            }

            if (HttpOk == UrlChecks)
            {
                return StrategyHealth.Works;
            }

            var ratio = (double)HttpOk / UrlChecks;
            if (ratio >= 0.9)
            {
                return StrategyHealth.AlmostWorks;
            }

            if (ratio >= 0.75)
            {
                return StrategyHealth.Unstable;
            }

            return StrategyHealth.NotWorking;
        }
    }
}

public sealed class TestReport
{
    public required string FilePath { get; init; }
    public required string FileName { get; init; }
    public required DateTime Timestamp { get; init; }
    public required IReadOnlyList<StrategyTestResult> Results { get; init; }
    public string? BestStrategyFileName { get; init; }
}

public sealed class ReportSnapshot
{
    public IReadOnlyList<TestReport> Reports { get; init; } = Array.Empty<TestReport>();
    public IReadOnlyDictionary<string, StrategyTestResult> LatestByStrategy { get; init; } =
        new Dictionary<string, StrategyTestResult>(StringComparer.OrdinalIgnoreCase);
    public TestReport? LatestReport => Reports.Count > 0 ? Reports[0] : null;
}

public sealed class StrategyEvaluation
{
    public required Strategy Strategy { get; init; }
    public StrategyTestResult? Result { get; init; }
    public bool FoundInLatestReport { get; init; }
    public bool IsRecommended { get; init; }
    public bool IsOutdated => Result != null && !FoundInLatestReport;
}

public sealed class StrategyBoard
{
    public required IReadOnlyList<StrategyEvaluation> Evaluations { get; init; }
    public string? RecommendedStrategyFileName { get; init; }

    public StrategyEvaluation? Find(string? fileName)
    {
        return fileName == null
            ? null
            : Evaluations.FirstOrDefault(e => e.Strategy.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class TestTarget
{
    public required string Key { get; init; }
    public required string RawValue { get; init; }
    public required string Group { get; init; }
    public string? Url { get; init; }
    public required string Host { get; init; }
    public bool IsPingOnly => Url == null;
    public string PrettyName => Regex.Replace(Key, "(?<=[a-z])(?=[A-Z])", " ");
}

public static class StrategyText
{
    public static string HealthLabel(StrategyHealth health)
    {
        return health switch
        {
            StrategyHealth.Works => "Работает",
            StrategyHealth.AlmostWorks => "Почти работает",
            StrategyHealth.Unstable => "С перебоями",
            StrategyHealth.NotWorking => "Не работает",
            StrategyHealth.LaunchFailed => "Ошибка запуска",
            _ => "Не проверялся"
        };
    }

    public static string FormatWhen(DateTime value)
    {
        var culture = CultureInfo.GetCultureInfo("ru-RU");
        var now = DateTime.Now;
        if (value.Date == now.Date)
        {
            return "сегодня, " + value.ToString("HH:mm", culture);
        }

        if (value.Date == now.Date.AddDays(-1))
        {
            return "вчера, " + value.ToString("HH:mm", culture);
        }

        return value.Year == now.Year
            ? value.ToString("d MMMM, HH:mm", culture)
            : value.ToString("d MMMM yyyy, HH:mm", culture);
    }

    public static string FormatShortDate(DateTime value)
    {
        var culture = CultureInfo.GetCultureInfo("ru-RU");
        return value.Year == DateTime.Now.Year
            ? value.ToString("d MMM", culture)
            : value.ToString("d MMM yyyy", culture);
    }
}
