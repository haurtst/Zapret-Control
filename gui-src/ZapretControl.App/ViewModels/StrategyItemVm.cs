using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using ZapretControl.Core;

namespace ZapretControl.App.ViewModels;

public sealed class StrategyItemVm : INotifyPropertyChanged
{
    public StrategyItemVm(StrategyEvaluation evaluation)
    {
        Evaluation = evaluation;
        Strategy = evaluation.Strategy;
        Result = evaluation.Result;
    }

    public StrategyEvaluation Evaluation { get; }
    public Strategy Strategy { get; }
    public StrategyTestResult? Result { get; }
    public int Rank { get; set; }
    public string RankText => Rank.ToString("00");
    public string FileName => Strategy.FileName;
    public string DisplayName => Strategy.DisplayName;
    public string FamilyLabel => Strategy.FamilyLabel;
    public string FileNameAndFamily => $"{Strategy.FileName}  ·  {Strategy.FamilyLabel}";
    public string MethodsLine => Strategy.MethodsLine;
    public string TagsLine => Strategy.Tags.Count == 0 ? "без DPI-методов" : string.Join("  ·  ", Strategy.Tags);
    public string Description => Strategy.Description;
    public IReadOnlyList<string> Tags => Strategy.Tags;
    public StrategyHealth Health => Result?.Health ?? StrategyHealth.Untested;
    public string StatusLabel => StrategyText.HealthLabel(Health);
    public Brush StatusBrush => UiPalette.StatusForeground(Health);
    public Brush StatusBackground => UiPalette.StatusBackground(Health);
    public bool IsRecommended => Evaluation.IsRecommended;
    public bool IsOutdated => Evaluation.IsOutdated;
    public bool IsNotRecommended => Strategy.IsNotRecommended;
    public bool IsLaunchFailed => Health == StrategyHealth.LaunchFailed;
    public bool HasWarning => !string.IsNullOrWhiteSpace(Strategy.ParseWarning) || IsNotRecommended;
    public double ScoreFraction => Result == null || Result.UrlChecks == 0 ? 0 : (double)Result.HttpOk / Result.UrlChecks;

    public string ScoreText
    {
        get
        {
            if (Result == null)
            {
                return "—";
            }

            return IsLaunchFailed ? "—" : $"{Result.HttpOk} / {Result.UrlChecks}";
        }
    }

    public string ScoreCaption
    {
        get
        {
            if (Result == null)
            {
                return "Нет данных о проверке";
            }

            if (IsLaunchFailed)
            {
                return "winws.exe не запустился";
            }

            return Health switch
            {
                StrategyHealth.Works => "Все HTTP/TLS-проверки пройдены",
                _ => $"{Result.HttpOk} из {Result.UrlChecks} HTTP/TLS-проверок"
            };
        }
    }

    public string PingText
    {
        get
        {
            if (Result == null || IsLaunchFailed)
            {
                return "Ping —";
            }

            return $"Ping {Result.PingOk} / {Result.PingTotal}";
        }
    }

    public string CheckedShort
    {
        get
        {
            if (Result == null)
            {
                return "не проверялся";
            }

            return StrategyText.FormatShortDate(Result.TestedAt) + (IsOutdated ? " · ранее" : string.Empty);
        }
    }

    public string CheckedTooltip
    {
        get
        {
            if (Result == null)
            {
                return "Способ ещё не проверялся. Запустите проверку на вкладке «Проверка».";
            }

            return (IsOutdated
                       ? "Результат из более старого отчёта: "
                       : "Последняя проверка: ")
                   + StrategyText.FormatWhen(Result.TestedAt)
                   + (Result.ReportFilePath == null ? string.Empty : "\n" + Path.GetFileName(Result.ReportFilePath));
        }
    }

    public string RowMeta => Result == null ? "Нет данных о проверке" : $"{PingText}   ·   {CheckedShort}";
    public string RecommendedLabel => IsRecommended ? "ЛУЧШИЙ ВЫБОР" : string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
