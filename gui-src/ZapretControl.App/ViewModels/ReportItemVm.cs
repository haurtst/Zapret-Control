using System.Globalization;
using System.Windows.Media;
using ZapretControl.Core;

namespace ZapretControl.App.ViewModels;

public sealed class ReportItemVm
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    public ReportItemVm(TestReport report, Func<string?, string?> resolveStrategyName, bool isNewest)
    {
        FilePath = report.FilePath;
        FileName = report.FileName;
        Timestamp = report.Timestamp;
        TimestampText = report.Timestamp.ToString("d MMMM yyyy, HH:mm", Russian);
        ShortDateText = StrategyText.FormatShortDate(report.Timestamp);
        BestDisplayName = report.BestStrategyFileName == null
            ? "не определён"
            : resolveStrategyName(report.BestStrategyFileName) ?? report.BestStrategyFileName ?? "не определён";
        IsNewest = isNewest;
        var checks = report.Results.Sum(r => r.UrlChecks);
        SummaryText = $"{report.Results.Count} {UiPalette.Plural(report.Results.Count, "способ", "способа", "способов")}  ·  {checks} {UiPalette.Plural(checks, "проверка", "проверки", "проверок")}";
        BadgeText = isNewest ? "ПОСЛЕДНИЙ" : string.Empty;
    }

    public string FilePath { get; }
    public string FileName { get; }
    public DateTime Timestamp { get; }
    public string TimestampText { get; }
    public string ShortDateText { get; }
    public string BestDisplayName { get; }
    public string SummaryText { get; }
    public bool IsNewest { get; }
    public string BadgeText { get; }
    public string BestLine => "Лучший: " + BestDisplayName;
}

public sealed class TargetGroupVm
{
    public required string Name { get; init; }
    public required string CountText { get; init; }
    public required string HostsLine { get; init; }
    public required Brush AccentBrush { get; init; }
    public required Brush AccentBackground { get; init; }
}

public sealed class LiveLineVm
{
    public required string Text { get; init; }
    public required Brush Foreground { get; init; }
    public required string Glyph { get; init; }
}
