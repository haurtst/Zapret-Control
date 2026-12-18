using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using ZapretControl.Core;

namespace ZapretControl.App.ViewModels;

public enum PingTargetState
{
    Idle,
    Checking,
    Success,
    Unreachable
}

public sealed class PingTargetVm : INotifyPropertyChanged
{
    private PingTargetState _state = PingTargetState.Idle;
    private int? _averageMs;
    private int? _minMs;
    private int _probesSucceeded;
    private int _probesAttempted;

    public PingTargetVm(TestTarget target)
    {
        Key = target.Key;
        Group = target.Group;
        Host = target.Host;
        DisplayName = ResourcePingService.DisplayName(target);
        IsPingOnly = target.IsPingOnly;
    }

    public string Key { get; }
    public string Group { get; }
    public string Host { get; }
    public string DisplayName { get; }
    public bool IsPingOnly { get; }
    public string Subtitle => IsPingOnly ? "ICMP-эхо" : Host;
    public PingTargetState State => _state;
    public bool IsChecking => _state == PingTargetState.Checking;
    public bool IsChecked => _state is PingTargetState.Success or PingTargetState.Unreachable;
    public bool IsReachable => _state == PingTargetState.Success;
    public int? AverageMs => _averageMs;
    public int? MinMs => _minMs;
    public PingQuality Quality => _state switch
    {
        PingTargetState.Success => ResourcePingService.Classify(_averageMs),
        PingTargetState.Unreachable => PingQuality.Unreachable,
        _ => PingQuality.Unknown
    };

    public string StatusText => _state switch
    {
        PingTargetState.Checking => "…",
        PingTargetState.Success => $"{_averageMs} мс",
        PingTargetState.Unreachable => "Нет ответа",
        _ => "—"
    };

    public string QualityLabel => _state switch
    {
        PingTargetState.Checking => "проверяем…",
        PingTargetState.Success => Quality switch
        {
            PingQuality.Excellent => "Отлично",
            PingQuality.Good => "Хорошо",
            _ => "Высокий пинг"
        },
        PingTargetState.Unreachable => "ICMP-таймаут",
        _ => "не проверялся"
    };

    public Brush StatusBrush
    {
        get
        {
            if (_state == PingTargetState.Checking) return UiPalette.Brush("#FFC66D");
            return Quality switch
            {
                PingQuality.Excellent => UiPalette.Brush("#68F0B4"),
                PingQuality.Good => UiPalette.Brush("#7DDCFF"),
                PingQuality.High => UiPalette.Brush("#FFC66D"),
                PingQuality.Unreachable => UiPalette.Brush("#FF8D99"),
                _ => UiPalette.Brush("#879AB6")
            };
        }
    }

    public Brush StatusBackground
    {
        get
        {
            if (_state == PingTargetState.Checking) return UiPalette.Brush("#3D3018");
            return Quality switch
            {
                PingQuality.Excellent => UiPalette.Brush("#173D32"),
                PingQuality.Good => UiPalette.Brush("#16394A"),
                PingQuality.High => UiPalette.Brush("#3D3018"),
                PingQuality.Unreachable => UiPalette.Brush("#3F2029"),
                _ => UiPalette.Brush("#1B2A40")
            };
        }
    }

    public string ToolTipText
    {
        get
        {
            return _state switch
            {
                PingTargetState.Checking => $"Измеряем задержку до {Host}…",
                PingTargetState.Success => $"Хост: {Host}\nСреднее: {_averageMs} мс\nМинимум: {_minMs} мс\nУспешных замеров: {_probesSucceeded} из {_probesAttempted}",
                PingTargetState.Unreachable => $"Хост {Host} не ответил на ICMP-запросы.\nПроверено замеров: {_probesAttempted}.\nICMP может блокироваться провайдером или брандмауэром.",
                _ => $"Хост: {Host}\nНажмите «Проверить пинги», чтобы измерить задержку."
            };
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetChecking()
    {
        _state = PingTargetState.Checking;
        _averageMs = null;
        _minMs = null;
        _probesSucceeded = 0;
        _probesAttempted = 0;
        RaiseAll();
    }

    public void ApplyResult(ResourcePingResult result)
    {
        _state = result.Reachable ? PingTargetState.Success : PingTargetState.Unreachable;
        _averageMs = result.AverageMs;
        _minMs = result.MinMs;
        _probesSucceeded = result.ProbesSucceeded;
        _probesAttempted = result.ProbesAttempted;
        RaiseAll();
    }

    public void ResetIdle()
    {
        _state = PingTargetState.Idle;
        _averageMs = null;
        _minMs = null;
        RaiseAll();
    }

    private void RaiseAll()
    {
        foreach (var name in new[]
                 {
                     nameof(State), nameof(IsChecking), nameof(IsChecked), nameof(IsReachable), nameof(Quality),
                     nameof(StatusText), nameof(QualityLabel), nameof(StatusBrush), nameof(StatusBackground), nameof(ToolTipText)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

public sealed class PingGroupVm : INotifyPropertyChanged
{
    public PingGroupVm(string name, string accent, string accentBackground)
    {
        Name = name;
        AccentBrush = UiPalette.Brush(accent);
        AccentBackground = UiPalette.Brush(accentBackground);
        Targets = new ObservableCollection<PingTargetVm>();
    }

    public string Name { get; }
    public Brush AccentBrush { get; }
    public Brush AccentBackground { get; }
    public ObservableCollection<PingTargetVm> Targets { get; }
    public int TotalCount => Targets.Count;
    public int RespondedCount => Targets.Count(t => t.IsReachable);
    public int CheckedCount => Targets.Count(t => t.IsChecked);
    public bool HasAnyResults => CheckedCount > 0;

    public double? AverageMs
    {
        get
        {
            var values = Targets.Where(t => t.AverageMs.HasValue).Select(t => (double)t.AverageMs!.Value).ToList();
            return values.Count == 0 ? null : values.Average();
        }
    }

    public string AverageText
    {
        get
        {
            if (!HasAnyResults)
            {
                return "—";
            }

            var average = AverageMs;
            return average.HasValue ? $"{Math.Round(average.Value)} мс" : "Нет ответа";
        }
    }

    public string ReachabilityText
    {
        get
        {
            if (!HasAnyResults)
            {
                return "ещё не проверялось";
            }

            if (RespondedCount > 0)
            {
                return $"{RespondedCount} из {TotalCount} отвечают";
            }

            return CheckedCount < TotalCount ? "проверяем…" : "никто не ответил";
        }
    }

    public Brush SummaryBrush
    {
        get
        {
            if (Targets.Any(t => t.IsChecking))
            {
                return UiPalette.Brush("#FFC66D");
            }

            if (!HasAnyResults)
            {
                return UiPalette.Brush("#879AB6");
            }

            return ResourcePingService.Classify(AverageMs.HasValue ? (int)Math.Round(AverageMs.Value) : null) switch
            {
                PingQuality.Excellent => UiPalette.Brush("#68F0B4"),
                PingQuality.Good => UiPalette.Brush("#7DDCFF"),
                PingQuality.High => UiPalette.Brush("#FFC66D"),
                PingQuality.Unreachable => UiPalette.Brush("#FF8D99"),
                _ => UiPalette.Brush("#879AB6")
            };
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void NotifyChanged()
    {
        OnPropertyChanged(nameof(RespondedCount));
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(HasAnyResults));
        OnPropertyChanged(nameof(AverageMs));
        OnPropertyChanged(nameof(AverageText));
        OnPropertyChanged(nameof(ReachabilityText));
        OnPropertyChanged(nameof(SummaryBrush));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
