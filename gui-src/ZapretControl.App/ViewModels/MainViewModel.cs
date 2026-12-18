using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ZapretControl.App.Services;
using ZapretControl.Core;

namespace ZapretControl.App.ViewModels;

public enum StrategyFilter
{
    All,
    Working,
    Issues,
    Untested
}

public sealed partial class MainViewModel : INotifyPropertyChanged
{
    public const string ProjectUrl = "https://github.com/Flowseal/zapret-discord-youtube";

    private readonly AppPaths _paths;
    private readonly AppLogger _logger;
    private readonly ConnectionManager _connections;
    private readonly AppState _state;
    private readonly Dispatcher _dispatcher;
    private readonly List<StrategyItemVm> _all = new();
    private readonly StringBuilder _logBuffer = new();
    private readonly DispatcherTimer _elapsedTimer;
    private IReadOnlyList<Strategy> _strategies = Array.Empty<Strategy>();
    private IReadOnlyList<TestTarget> _targets = Array.Empty<TestTarget>();
    private ReportSnapshot _reports = new();
    private StrategyBoard _board = new() { Evaluations = Array.Empty<StrategyEvaluation>() };
    private StrategyItemVm? _selectedItem;
    private ConnectionSnapshot _connection = ConnectionSnapshot.None;
    private ConnectionSnapshot? _preTestConnection;
    private StrategyFilter _filter = StrategyFilter.All;
    private string _searchText = string.Empty;
    private bool _rebuilding;
    private bool _isBusy;
    private string? _busyAction;
    private string? _lastError;
    private bool _isTesting;
    private CancellationTokenSource? _testCts;
    private readonly Stopwatch _testWatch = new();
    private double _testPercent;
    private string _testPercentText = "0%";
    private string _testHeadline = string.Empty;
    private string _testCurrentName = string.Empty;
    private string _testDetailText = string.Empty;
    private string _testElapsedText = "Прошло 00:00";
    private string _testCompletedCountText = string.Empty;
    private bool _hasLastRun;
    private string _lastRunTitle = string.Empty;
    private string _lastRunSummary = string.Empty;
    private string _lastRunMeta = string.Empty;
    private string _logText = string.Empty;
    private bool _toastVisible;
    private string _toastText = string.Empty;
    private string _toastTitle = string.Empty;
    private Brush _toastAccent = UiPalette.Brush("#68F0B4");
    private string _toastGlyph = "✓";
    private CancellationTokenSource? _toastCts;

    public MainViewModel(
        AppPaths paths,
        AppLogger logger,
        ConnectionManager connections,
        AppState state,
        bool isAdministrator,
        bool previewDisconnected = false,
        string? previewLatestVersion = null,
        bool previewPings = false)
    {
        _paths = paths;
        _logger = logger;
        _connections = connections;
        _state = state;
        IsAdmin = isAdministrator;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        VisibleStrategies = new ObservableCollection<StrategyItemVm>();
        Reports = new ObservableCollection<ReportItemVm>();
        TargetGroups = new ObservableCollection<TargetGroupVm>();
        LiveLines = new ObservableCollection<LiveLineVm>();

        _elapsedTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _elapsedTimer.Tick += (_, _) =>
        {
            if (_isTesting)
            {
                TestElapsedText = "Прошло " + FormatDuration(_testWatch.Elapsed);
            }
        };

        LoadInitialLog();
        _logger.LineAdded += OnLoggerLine;
        _connections.StateChanged += OnConnectionStateChanged;
        InitializeUpdatesAndPings(previewLatestVersion, previewPings);

        _connection = previewDisconnected ? ConnectionSnapshot.None : _connections.RefreshFromSystem(false);
        ReloadData(null);
        RaiseConnectionUi();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public AppPaths Paths => _paths;
    public bool IsAdmin { get; }
    public bool IsLimitedMode => !IsAdmin;
    public string RootPath => _paths.RootPath;
    public string ResultsPath => _paths.ResultsDirectory;
    public string LogFilePath => _logger.LogFilePath;
    public string ProjectVersion => "Zapret Control 1.3";
    public string GitHubUrl => ProjectUrl;

    public ObservableCollection<StrategyItemVm> VisibleStrategies { get; }
    public ObservableCollection<ReportItemVm> Reports { get; }
    public ObservableCollection<TargetGroupVm> TargetGroups { get; }
    public ObservableCollection<LiveLineVm> LiveLines { get; }

    public bool IsBusy => _isBusy;
    public bool CanInteract => !_isBusy;
    public bool HasVisibleStrategies => VisibleStrategies.Count > 0;
    public bool HasReports => Reports.Count > 0;
    public bool HasLiveLines => LiveLines.Count > 0;

    public bool AccessBannerVisible => !IsAdmin;
    public string AccessStatusText => IsAdmin ? "Права администратора" : "Ограниченный режим";
    public string AccessStatusDetail => IsAdmin
        ? "Подключение и проверка доступны"
        : "Только просмотр · нужен запуск от администратора";
    public Brush AccessStatusBrush => IsAdmin ? UiPalette.Brush("#68F0B4") : UiPalette.Brush("#FFC66D");
    public string AccessIcon => IsAdmin ? "\uE7BA" : "\uE7BA";

    public StrategyItemVm? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (_rebuilding)
            {
                _selectedItem = value;
                return;
            }

            if (ReferenceEquals(_selectedItem, value))
            {
                return;
            }

            _selectedItem = value;
            if (value != null)
            {
                _state.SelectedStrategyFileName = value.FileName;
                SaveState();
                if (!_isBusy)
                {
                    _lastError = null;
                }
            }

            OnPropertyChanged();
            RaiseSelectedProperties();
            RaiseConnectionUi();
        }
    }

    public bool HasSelection => _selectedItem != null;
    public string SelectedDisplayName => _selectedItem?.DisplayName ?? "Способ не выбран";
    public string SelectedFileName => _selectedItem?.FileName ?? string.Empty;
    public string SelectedFamilyLabel => _selectedItem?.FamilyLabel ?? string.Empty;
    public string SelectedMethodsLine => _selectedItem?.MethodsLine ?? "—";
    public string SelectedTagsLine => _selectedItem?.TagsLine ?? "—";
    public string SelectedDescription => _selectedItem?.Description ?? string.Empty;
    public string SelectedRulesText => _selectedItem == null
        ? string.Empty
        : $"{_selectedItem.Strategy.SegmentCount} {UiPalette.Plural(_selectedItem.Strategy.SegmentCount, "правило", "правила", "правил")} в цепочке";
    public string SelectedScoreText => _selectedItem?.ScoreText ?? "—";
    public string SelectedScoreCaption => _selectedItem?.ScoreCaption ?? "Нет данных о проверке";
    public string SelectedPingText => _selectedItem?.PingText ?? "Ping —";
    public string SelectedCheckedText
    {
        get
        {
            if (_selectedItem?.Result == null)
            {
                return "Способ ещё не проверялся";
            }

            return StrategyText.FormatWhen(_selectedItem.Result.TestedAt)
                   + (_selectedItem.IsOutdated ? "  ·  по прошлому отчёту" : string.Empty);
        }
    }

    public string SelectedCheckedTooltip => _selectedItem?.CheckedTooltip ?? string.Empty;
    public bool SelectedHasResult => _selectedItem?.Result != null && !_selectedItem.IsLaunchFailed;
    public double SelectedScoreFraction => _selectedItem?.ScoreFraction ?? 0;
    public Brush SelectedStatusBrush => _selectedItem?.StatusBrush ?? UiPalette.Brush("#A6B4CC");
    public Brush SelectedStatusBackground => _selectedItem?.StatusBackground ?? UiPalette.Brush("#1B2A40");
    public string SelectedStatusLabel => _selectedItem?.StatusLabel ?? "Не выбран";
    public bool SelectedIsRecommended => _selectedItem?.IsRecommended ?? false;
    public bool SelectedIsNotRecommended => _selectedItem?.IsNotRecommended ?? false;
    public bool SelectedIsOutdated => _selectedItem?.IsOutdated ?? false;
    public bool SelectedHasWarning => _selectedItem?.HasWarning ?? false;
    public string SelectedTestButtonText => "Проверить " + SelectedDisplayName;
    public IReadOnlyList<Strategy> AllStrategies => _strategies;
    public Strategy? SelectedStrategy => _selectedItem?.Strategy;

    public int WorksCount => _all.Count(i => i.Health == StrategyHealth.Works);
    public int AlmostCount => _all.Count(i => i.Health == StrategyHealth.AlmostWorks);
    public int UnstableCount => _all.Count(i => i.Health == StrategyHealth.Unstable);
    public int FailedCount => _all.Count(i => i.Health is StrategyHealth.NotWorking or StrategyHealth.LaunchFailed);
    public int UntestedCount => _all.Count(i => i.Health == StrategyHealth.Untested);
    public int TotalCount => _all.Count;
    public string SummaryHeadline => WorksCount + " " + UiPalette.Plural(WorksCount, "способ", "способа", "способов");
    public string SummaryNoun => UiPalette.Plural(WorksCount, "способ", "способа", "способов");
    public string SummaryVerb => WorksCount == 1 ? "работает полностью" : "работают полностью";
    public string LatestTestShortText => _reports.LatestReport == null ? "нет данных" : StrategyText.FormatShortDate(_reports.LatestReport.Timestamp);
    public string LatestTestFullText => _reports.LatestReport == null ? "Проверок ещё не было" : StrategyText.FormatWhen(_reports.LatestReport.Timestamp);
    public string BoardSummaryText
    {
        get
        {
            var baseText = $"{TotalCount} {UiPalette.Plural(TotalCount, "способ", "способа", "способов")}";
            var recommended = _all.FirstOrDefault(i => i.IsRecommended);
            return recommended == null ? baseText : $"{baseText}  ·  рекомендуем {recommended.DisplayName}";
        }
    }

    public string AccessHintText => IsAdmin
        ? "Приложение запущено с правами администратора."
        : "Сейчас доступен только просмотр. Нажмите «Перезапустить от администратора».";
    public string AdminStatusText => IsAdmin ? "Да · UAC подтверждён" : "Нет · ограниченный режим";
    public string GameFilterSummary
    {
        get
        {
            if (!File.Exists(_paths.GameFilterFile))
            {
                return "Выключен";
            }

            var mode = File.ReadLines(_paths.GameFilterFile).FirstOrDefault()?.Trim().ToLowerInvariant() ?? string.Empty;
            return mode switch
            {
                "all" => "Включён · TCP и UDP",
                "tcp" => "Включён · только TCP",
                "udp" => "Включён · только UDP",
                _ => "Неизвестный режим"
            };
        }
    }
    public string GameFilterDescription => "Значение читается из utils\\game_filter.enabled и учитывается при разборе способов.";
    public string ServiceSummaryText
    {
        get
        {
            var info = _connections.QueryService();
            if (!info.Exists)
            {
                return "Не установлена";
            }

            if (info.State == WindowsServiceState.Running)
            {
                if (!info.IsOwnedByCurrentRepository)
                {
                    return "Работает · установлена из другой папки";
                }

                var name = ResolveStrategyName(info.InstalledStrategyFileName);
                return name == null ? "Работает" : "Работает · " + name;
            }

            if (info.State == WindowsServiceState.Stopped)
            {
                return "Установлена · остановлена";
            }

            if (info.State == WindowsServiceState.Unknown)
            {
                return "Состояние неизвестно";
            }

            return info.State switch
            {
                WindowsServiceState.StartPending => "Запускается",
                WindowsServiceState.StopPending => "Останавливается",
                _ => "Установлена"
            };
        }
    }
    public string ServiceDescription
    {
        get
        {
            var info = _connections.QueryService();
            return info.IsOwnedByCurrentRepository
                ? "Служба из этой папки. На время работы GUI она временно останавливается и не удаляется."
                : info.Exists
                    ? "Служба найдена, но её путь указывает на другую копию zapret. Приложение не будет ей управлять."
                    : "Приложение запускает winws.exe напрямую. Установка в автозапуск не требуется для работы.";
        }
    }
    public string TargetFileSummary => $"{_targets.Count} {UiPalette.Plural(_targets.Count, "цель", "цели", "целей")}  ·  {_targets.Count(t => !t.IsPingOnly) * 3} HTTP/TLS-проверок";
    public string TargetFileDescription => "Цели берутся из utils\\targets.txt. Для сайтов проверяются HTTP/1.1, TLS 1.2 и TLS 1.3, для всех целей — Ping.";
    public string ReportsButtonSummary => Reports.Count == 0
        ? "Отчётов пока нет"
        : $"{Reports.Count} {UiPalette.Plural(Reports.Count, "отчёт", "отчёта", "отчётов")}  ·  последний {LatestTestShortText}";
    public string RulesDetails => "Приложение читает аргументы из BAT-файлов и запускает bin\\winws.exe напрямую. BAT-файлы и служба не изменяются.";

    // ----- Состояние подключения и главной кнопки -----

    public string ConnectButtonText
    {
        get
        {
            if (_busyAction == "connecting") return "Подключаем…";
            if (_busyAction == "disconnecting") return "Отключаем…";
            if (IsSelectedActive) return "Отключить";
            if (_connection.IsConnected) return "Переключить";
            return "Подключить";
        }
    }

    public bool IsConnected => _connection.IsConnected;
    public bool IsSelectedActive => _selectedItem != null
                                    && _connection.IsConnected
                                    && !string.IsNullOrWhiteSpace(_connection.StrategyFileName)
                                    && string.Equals(_connection.StrategyFileName, _selectedItem.FileName, StringComparison.OrdinalIgnoreCase);
    public bool IsGloballyConnected => _connection.IsConnected;
    public string ActiveDisplayName
    {
        get
        {
            if (_connection.StrategyFileName != null)
            {
                return ResolveStrategyName(_connection.StrategyFileName) ?? _connection.StrategyFileName;
            }

            return _connection.Kind == ConnectionKind.Service ? "служба zapret" : "неизвестный способ";
        }
    }

    public string ConnectionError => Shorten(_lastError ?? string.Empty, 250);
    public bool HasConnectionError => !string.IsNullOrWhiteSpace(_lastError) && !_isBusy;

    public string HeroStatusTitle
    {
        get
        {
            if (_isBusy && _busyAction == "connecting")
            {
                return _connection.IsConnected ? "Переключаем…" : "Подключаем…";
            }

            if (_isBusy && _busyAction == "disconnecting") return "Отключаем…";
            if (_isBusy && _busyAction == "testing") return "Идёт проверка";
            if (HasConnectionError) return "Не удалось выполнить действие";
            if (IsSelectedActive) return "Подключено";
            if (_connection.IsConnected) return "Сейчас активно: " + ActiveDisplayName;
            return "Не подключено";
        }
    }

    public string HeroStatusSubtitle
    {
        get
        {
            if (_isBusy && _busyAction == "connecting")
            {
                return "Запускаем winws.exe и применяем выбранные правила…";
            }

            if (_isBusy && _busyAction == "disconnecting")
            {
                return "Останавливаем обход и освобождаем WinDivert…";
            }

            if (_isBusy && _busyAction == "testing")
            {
                return _preTestConnection?.IsConnected == true
                    ? "Подключение временно приостановлено и вернётся после завершения."
                    : "Проверяем доступность целей для выбранных способов.";
            }

            if (HasConnectionError)
            {
                return ConnectionError;
            }

            if (IsSelectedActive)
            {
                return _connection.Kind == ConnectionKind.Service
                    ? $"{ActiveDisplayName}  ·  служба Windows zapret"
                    : $"{ActiveDisplayName}  ·  запущено приложением";
            }

            if (_connection.IsConnected)
            {
                return "Выбран другой способ. Нажмите «Переключить», чтобы сменить активный.";
            }

            if (_selectedItem == null)
            {
                return "Выберите способ из списка ниже.";
            }

            if (_selectedItem.Result == null)
            {
                return "Способ ещё не проверялся — подключиться всё равно можно.";
            }

            if (_selectedItem.IsLaunchFailed)
            {
                return "winws.exe не запустился в прошлом тесте. Выберите другой способ.";
            }

            return _selectedItem.Health switch
            {
                StrategyHealth.Works => "Последняя проверка пройдена. Нажмите, чтобы включить обход.",
                StrategyHealth.AlmostWorks => "Почти все проверки пройдены — можно пробовать.",
                StrategyHealth.Unstable => "Работал с перебоями. Попробуйте его или выберите другой.",
                _ => "В прошлом тесте не работал, но попробовать всё равно можно."
            };
        }
    }

    public Brush HeroStatusBrush
    {
        get
        {
            if (HasConnectionError) return UiPalette.Brush("#FF8D99");
            if (_isBusy) return UiPalette.Brush("#FFC66D");
            if (IsSelectedActive) return UiPalette.Brush("#68F0B4");
            if (_connection.IsConnected) return UiPalette.Brush("#7DDCFF");
            return UiPalette.Brush("#90A3C0");
        }
    }

    public string GlobalStatusText
    {
        get
        {
            if (_isBusy && _busyAction == "testing") return "Идёт проверка";
            if (_connection.IsConnected) return "Подключено";
            return "Не подключено";
        }
    }

    public Brush GlobalStatusBrush
    {
        get
        {
            if (_isBusy && _busyAction == "testing") return UiPalette.Brush("#FFC66D");
            return _connection.IsConnected ? UiPalette.Brush("#68F0B4") : UiPalette.Brush("#7E8FA9");
        }
    }

    public string TestRestoreHint
    {
        get
        {
            var previous = _isTesting ? _preTestConnection : _connection;
            if (previous?.IsConnected == true)
            {
                var name = ResolveStrategyName(previous.StrategyFileName) ?? "служба zapret";
                return $"Сейчас обход включён ({name}). На время проверки он будет приостановлен и затем восстановлен автоматически.";
            }

            return "Сейчас обход выключен. После проверки он останется выключенным — подключите подходящий способ вручную.";
        }
    }

    // ----- Проверка -----

    public bool IsTesting => _isTesting;
    public double TestPercent
    {
        get => _testPercent;
        private set
        {
            _testPercent = value;
            OnPropertyChanged();
        }
    }
    public string TestPercentText => _testPercentText;
    public string TestHeadline => _testHeadline;
    public string TestCurrentName => _testCurrentName;
    public string TestDetailText => _testDetailText;
    public string TestElapsedText
    {
        get => _testElapsedText;
        private set
        {
            _testElapsedText = value;
            OnPropertyChanged();
        }
    }
    public string TestCompletedCountText => _testCompletedCountText;
    public bool HasLastRun => _hasLastRun;
    public string LastRunTitle => _lastRunTitle;
    public string LastRunSummary => _lastRunSummary;
    public string LastRunMeta => _lastRunMeta;

    public async Task StartTestsAsync(IReadOnlyList<Strategy> strategies)
    {
        if (_isBusy || strategies.Count == 0)
        {
            return;
        }

        if (!IsAdmin)
        {
            ShowToast("Для проверки нужны права администратора. Перезапустите Zapret Control от имени администратора.", true);
            return;
        }

        var previous = _connections.RefreshFromSystem(false);
        if (previous.IsForeignService)
        {
            ShowToast("Служба zapret установлена из другой папки. Приложение не будет её останавливать.", true);
            return;
        }

        _preTestConnection = previous;
        _isBusy = true;
        _busyAction = "testing";
        _isTesting = true;
        _hasLastRun = false;
        _lastError = null;
        _testCts = new CancellationTokenSource();
        LiveLines.Clear();
        OnPropertyChanged(nameof(HasLiveLines));
        _testWatch.Restart();
        _elapsedTimer.Start();
        TestElapsedText = "Прошло 00:00";
        TestPercent = 0;
        _testPercentText = "0%";
        _testHeadline = "Подготовка к проверке";
        _testCurrentName = strategies[0].DisplayName;
        _testDetailText = "Останавливаем текущее подключение…";
        _testCompletedCountText = $"Проверено способов: 0 из {strategies.Count}";
        RaiseTestingProperties();
        RaiseBusyProperties();
        RaiseConnectionUi();
        OnPropertyChanged(nameof(TestRestoreHint));

        TestRunResult? runResult = null;
        var cancelled = false;
        try
        {
            _logger.Info($"Запуск проверки: {strategies.Count} {UiPalette.Plural(strategies.Count, "способ", "способа", "способов")}, {_targets.Count} целей.");
            if (previous.IsConnected)
            {
                _logger.Info($"Приостанавливаю подключение «{ActiveDisplayName}» на время проверки…");
                await _connections.DisconnectAsync();
            }

            var options = new TestEngineOptions
            {
                Log = message => _logger.Info(message)
            };
            var engine = new TestEngine(_paths.ResultsDirectory);
            var progress = new Progress<TestProgress>(OnTestProgress);
            runResult = await engine.RunAsync(strategies.ToList(), _targets, options, progress, _testCts.Token);

            ReloadData(_selectedItem?.FileName);
            _hasLastRun = true;
            SetLastRun(runResult);
            _logger.Ok($"Проверка завершена за {FormatDuration(runResult.Duration)}. Лучший результат: {ResolveStrategyName(runResult.BestStrategyFileName) ?? "не определён"}. Отчёт: {runResult.Report.FileName}");
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            _logger.Warn("Проверка остановлена пользователем. Незавершённые результаты не сохранены.");
        }
        catch (Exception ex)
        {
            _logger.Error("Проверка не выполнена: " + ex.Message);
            ShowToast("Не удалось выполнить проверку: " + ex.Message, true);
        }
        finally
        {
            try
            {
                if (previous.IsConnected)
                {
                    var lookup = _strategies.ToDictionary(s => s.FileName, StringComparer.OrdinalIgnoreCase);
                    await _connections.RestoreAsync(previous, lookup);
                }
            }
            catch (Exception ex)
            {
                _lastError = "Не удалось восстановить подключение: " + ex.Message;
                _logger.Error(_lastError);
                ShowToast(_lastError, true);
            }

            _testWatch.Stop();
            _elapsedTimer.Stop();
            _testCts?.Dispose();
            _testCts = null;
            _isTesting = false;
            _isBusy = false;
            _busyAction = null;
            _preTestConnection = null;
            RaiseTestingProperties();
            RaiseBusyProperties();
            OnPropertyChanged(nameof(IsTesting));
            OnPropertyChanged(nameof(TestRestoreHint));
            RaiseConnectionUi();
            RaiseSummaryProperties();

            if (runResult != null)
            {
                var best = ResolveStrategyName(runResult.BestStrategyFileName);
                ShowToast(best == null
                    ? "Проверка завершена, но ни один способ не запустился. Подробности — в журнале."
                    : $"Проверка завершена. Лучший результат: {best}.", best == null);
            }
            else if (cancelled && _lastError == null)
            {
                ShowToast("Проверка остановлена. Подключение восстановлено, если оно было активно.", false, false);
            }
        }
    }

    public Task StartAllTestsAsync()
    {
        return StartTestsAsync(_strategies);
    }

    public Task StartSelectedTestAsync()
    {
        return _selectedItem == null
            ? Task.CompletedTask
            : StartTestsAsync(new[] { _selectedItem.Strategy });
    }

    public void CancelTests()
    {
        if (!_isTesting)
        {
            return;
        }

        if (_testCts != null && !_testCts.IsCancellationRequested)
        {
            _logger.Warn("Останавливаю проверку по запросу пользователя…");
            _testCts.Cancel();
            _testDetailText = "Останавливаем проверку и восстанавливаем подключение…";
            OnPropertyChanged(nameof(TestDetailText));
        }
    }

    // ----- Действия с подключением -----

    public async Task ConnectButtonAsync()
    {
        if (_isBusy)
        {
            return;
        }

        if (!IsAdmin)
        {
            ShowToast("Для управления подключением нужны права администратора. Нажмите кнопку в жёлтой плашке сверху.", true);
            return;
        }

        if (_selectedItem == null)
        {
            ShowToast("Сначала выберите способ из списка.", true);
            return;
        }

        _isBusy = true;
        _lastError = null;
        _busyAction = IsSelectedActive ? "disconnecting" : "connecting";
        RaiseBusyProperties();
        RaiseConnectionUi();
        try
        {
            if (IsSelectedActive)
            {
                await _connections.DisconnectAsync();
            }
            else
            {
                await _connections.ConnectAsync(_selectedItem.Strategy);
            }
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            _logger.Error("Действие с подключением не выполнено: " + ex.Message);
            ShowToast(ex.Message, true);
        }
        finally
        {
            _isBusy = false;
            _busyAction = null;
            RaiseBusyProperties();
            RaiseConnectionUi();
            RaiseSummaryProperties();
        }
    }

    // ----- Поиск, фильтры, логи -----

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (string.Equals(_searchText, value, StringComparison.Ordinal))
            {
                return;
            }

            _searchText = value ?? string.Empty;
            OnPropertyChanged();
            RebuildVisible(null);
        }
    }

    public StrategyFilter Filter => _filter;

    public void SetFilter(StrategyFilter filter)
    {
        if (_filter == filter)
        {
            return;
        }

        _filter = filter;
        RebuildVisible(null);
    }

    public string LogText
    {
        get => _logText;
        private set
        {
            _logText = value;
            OnPropertyChanged();
        }
    }

    public bool ToastVisible
    {
        get => _toastVisible;
        private set
        {
            _toastVisible = value;
            OnPropertyChanged();
        }
    }
    public string ToastText => _toastText;
    public string ToastTitle => _toastTitle;
    public Brush ToastAccent => _toastAccent;
    public string ToastGlyph => _toastGlyph;

    public void ShowToast(string text, bool isError = false, bool isSuccess = true)
    {
        _toastCts?.Cancel();
        _toastCts = new CancellationTokenSource();
        _toastText = Shorten(text, 270);
        _toastTitle = isError ? "Ошибка" : isSuccess ? "Готово" : "Информация";
        _toastAccent = isError ? UiPalette.Brush("#FF8D99") : isSuccess ? UiPalette.Brush("#68F0B4") : UiPalette.Brush("#7DDCFF");
        _toastGlyph = isError ? "!" : isSuccess ? "✓" : "i";
        ToastVisible = true;
        OnPropertyChanged(nameof(ToastText));
        OnPropertyChanged(nameof(ToastTitle));
        OnPropertyChanged(nameof(ToastAccent));
        OnPropertyChanged(nameof(ToastGlyph));
        var token = _toastCts.Token;
        var duration = isError ? 7000 : 4500;
        _ = Task.Delay(duration, token).ContinueWith(task =>
        {
            if (!task.IsCanceled && !token.IsCancellationRequested)
            {
                try
                {
                    _dispatcher.BeginInvoke(new Action(() => ToastVisible = false));
                }
                catch
                {
                }
            }
        }, TaskScheduler.Default);
    }

    public void SaveWindowSize(double width, double height)
    {
        _state.WindowWidth = width;
        _state.WindowHeight = height;
        SaveState();
    }

    public void ShutdownImmediately()
    {
        try
        {
            _testCts?.Cancel();
        }
        catch
        {
        }

        _elapsedTimer.Stop();
        ShutdownExtensions();
        _connections.Shutdown();
        _logger.Info("Zapret Control завершает работу.");
        SaveState();
    }

    // ----- Внутреннее -----

    private void ReloadData(string? preferredFileName)
    {
        var parser = new BatStrategyParser(_paths.RootPath);
        _strategies = parser.ParseAll();
        _targets = new TargetsParser().ParseFile(_paths.TargetsFile);
        _reports = ReportStore.Load(_paths.ResultsDirectory);
        _board = StrategyEvaluator.Evaluate(_strategies, _reports);

        var ordered = _board.Evaluations
            .Select(e => new StrategyItemVm(e))
            .OrderBy(v => v.IsRecommended ? 0 : 1)
            .ThenBy(v => UiPalette.HealthOrder(v.Health))
            .ThenBy(v => v.IsOutdated ? 1 : 0)
            .ThenByDescending(v => v.Result?.HttpOk ?? -1)
            .ThenByDescending(v => v.Result?.PingOk ?? -1)
            .ThenBy(v => v.Strategy.SortIndex)
            .ToList();
        _all.Clear();
        _all.AddRange(ordered);
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Rank = i + 1;
        }

        BuildTargetGroups();
        BuildPingGroups();
        BuildReports();

        var wanted = preferredFileName
                     ?? _selectedItem?.FileName
                     ?? (ResolveExisting(_state.SelectedStrategyFileName) ? _state.SelectedStrategyFileName : null)
                     ?? (ResolveExisting(_connection.StrategyFileName) ? _connection.StrategyFileName : null)
                     ?? _board.RecommendedStrategyFileName;
        RebuildVisible(wanted);
        RaiseSummaryProperties();
        OnPropertyChanged(nameof(ReportsButtonSummary));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(BoardSummaryText));
        OnPropertyChanged(nameof(TargetFileSummary));
        OnPropertyChanged(nameof(ServiceSummaryText));
        OnPropertyChanged(nameof(ServiceDescription));
        OnPropertyChanged(nameof(GameFilterSummary));
    }

    private void RebuildVisible(string? preferredFileName)
    {
        var wanted = preferredFileName ?? _selectedItem?.FileName ?? _state.SelectedStrategyFileName;
        var search = _searchText.Trim();
        bool Matches(StrategyItemVm item)
        {
            var byFilter = _filter switch
            {
                StrategyFilter.Working => item.Health is StrategyHealth.Works or StrategyHealth.AlmostWorks,
                StrategyFilter.Issues => item.Health is StrategyHealth.Unstable or StrategyHealth.NotWorking or StrategyHealth.LaunchFailed,
                StrategyFilter.Untested => item.Health == StrategyHealth.Untested,
                _ => true
            };
            if (!byFilter)
            {
                return false;
            }

            if (search.Length == 0)
            {
                return true;
            }

            return item.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
                   || item.FileName.Contains(search, StringComparison.OrdinalIgnoreCase)
                   || item.FamilyLabel.Contains(search, StringComparison.OrdinalIgnoreCase)
                   || item.MethodsLine.Contains(search, StringComparison.OrdinalIgnoreCase)
                   || item.StatusLabel.Contains(search, StringComparison.OrdinalIgnoreCase)
                   || item.Strategy.Tags.Any(tag => tag.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        var filtered = _all.Where(Matches).ToList();
        _rebuilding = true;
        VisibleStrategies.Clear();
        foreach (var item in filtered)
        {
            VisibleStrategies.Add(item);
        }

        var pick = filtered.FirstOrDefault(i => wanted != null && i.FileName.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                   ?? filtered.FirstOrDefault();
        _selectedItem = pick;
        if (pick != null)
        {
            _state.SelectedStrategyFileName = pick.FileName;
        }

        _rebuilding = false;
        OnPropertyChanged(nameof(SelectedItem));
        OnPropertyChanged(nameof(HasVisibleStrategies));
        RaiseSelectedProperties();
        RaiseConnectionUi();
        SaveState();
    }

    private void RaiseSelectedProperties()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedDisplayName));
        OnPropertyChanged(nameof(SelectedFileName));
        OnPropertyChanged(nameof(SelectedFamilyLabel));
        OnPropertyChanged(nameof(SelectedMethodsLine));
        OnPropertyChanged(nameof(SelectedTagsLine));
        OnPropertyChanged(nameof(SelectedDescription));
        OnPropertyChanged(nameof(SelectedRulesText));
        OnPropertyChanged(nameof(SelectedScoreText));
        OnPropertyChanged(nameof(SelectedScoreCaption));
        OnPropertyChanged(nameof(SelectedPingText));
        OnPropertyChanged(nameof(SelectedCheckedText));
        OnPropertyChanged(nameof(SelectedCheckedTooltip));
        OnPropertyChanged(nameof(SelectedHasResult));
        OnPropertyChanged(nameof(SelectedScoreFraction));
        OnPropertyChanged(nameof(SelectedStatusBrush));
        OnPropertyChanged(nameof(SelectedStatusBackground));
        OnPropertyChanged(nameof(SelectedStatusLabel));
        OnPropertyChanged(nameof(SelectedIsRecommended));
        OnPropertyChanged(nameof(SelectedIsNotRecommended));
        OnPropertyChanged(nameof(SelectedIsOutdated));
        OnPropertyChanged(nameof(SelectedHasWarning));
        OnPropertyChanged(nameof(SelectedTestButtonText));
    }

    private void RaiseSummaryProperties()
    {
        OnPropertyChanged(nameof(WorksCount));
        OnPropertyChanged(nameof(AlmostCount));
        OnPropertyChanged(nameof(UnstableCount));
        OnPropertyChanged(nameof(FailedCount));
        OnPropertyChanged(nameof(UntestedCount));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(SummaryHeadline));
        OnPropertyChanged(nameof(SummaryNoun));
        OnPropertyChanged(nameof(SummaryVerb));
        OnPropertyChanged(nameof(LatestTestShortText));
        OnPropertyChanged(nameof(LatestTestFullText));
        OnPropertyChanged(nameof(BoardSummaryText));
        OnPropertyChanged(nameof(ReportsButtonSummary));
    }

    private void RaiseBusyProperties()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanInteract));
        OnPropertyChanged(nameof(CanInstallUpdate));
    }

    private void RaiseConnectionUi()
    {
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsSelectedActive));
        OnPropertyChanged(nameof(IsGloballyConnected));
        OnPropertyChanged(nameof(ConnectButtonText));
        OnPropertyChanged(nameof(ActiveDisplayName));
        OnPropertyChanged(nameof(ConnectionError));
        OnPropertyChanged(nameof(HasConnectionError));
        OnPropertyChanged(nameof(HeroStatusTitle));
        OnPropertyChanged(nameof(HeroStatusSubtitle));
        OnPropertyChanged(nameof(HeroStatusBrush));
        OnPropertyChanged(nameof(GlobalStatusText));
        OnPropertyChanged(nameof(GlobalStatusBrush));
        OnPropertyChanged(nameof(TestRestoreHint));
        OnPropertyChanged(nameof(ServiceSummaryText));
        OnPropertyChanged(nameof(ServiceDescription));
    }

    private void RaiseTestingProperties()
    {
        OnPropertyChanged(nameof(IsTesting));
        OnPropertyChanged(nameof(TestPercent));
        OnPropertyChanged(nameof(TestPercentText));
        OnPropertyChanged(nameof(TestHeadline));
        OnPropertyChanged(nameof(TestCurrentName));
        OnPropertyChanged(nameof(TestDetailText));
        OnPropertyChanged(nameof(TestElapsedText));
        OnPropertyChanged(nameof(TestCompletedCountText));
        OnPropertyChanged(nameof(HasLastRun));
        OnPropertyChanged(nameof(LastRunTitle));
        OnPropertyChanged(nameof(LastRunSummary));
        OnPropertyChanged(nameof(LastRunMeta));
    }

    private void OnTestProgress(TestProgress progress)
    {
        if (!_isTesting)
        {
            return;
        }

        var displayName = ResolveStrategyName(progress.StrategyFileName) ?? progress.StrategyFileName;
        var targetFraction = progress.TotalTargets == 0 ? 1 : (double)progress.CompletedTargets / progress.TotalTargets;
        var overall = progress.Stage switch
        {
            "completed" => (double)progress.StrategyIndex / progress.StrategyCount,
            "checking" => (progress.StrategyIndex - 1 + targetFraction) / progress.StrategyCount,
            _ => (double)(progress.StrategyIndex - 1) / progress.StrategyCount
        };
        TestPercent = Math.Clamp(overall * 100, 0, 100);
        _testPercentText = Math.Round(TestPercent).ToString(CultureInfo.InvariantCulture) + "%";
        _testCurrentName = displayName;
        switch (progress.Stage)
        {
            case "starting":
                _testHeadline = $"Подготавливаем способ {progress.StrategyIndex} из {progress.StrategyCount}";
                _testDetailText = "Запускаем winws.exe и ждём готовности…";
                _testCompletedCountText = $"Проверено способов: {progress.StrategyIndex - 1} из {progress.StrategyCount}";
                break;
            case "checking":
                _testHeadline = $"Проверяем способ {progress.StrategyIndex} из {progress.StrategyCount}";
                _testDetailText = $"Проверяем цели · {progress.CompletedTargets} из {progress.TotalTargets}";
                _testCompletedCountText = $"Проверено способов: {progress.StrategyIndex - 1} из {progress.StrategyCount}";
                break;
            default:
                _testHeadline = $"Способ {progress.StrategyIndex} из {progress.StrategyCount} готов";
                _testDetailText = "Результат сохранён в памяти, переходим к следующему…";
                _testCompletedCountText = $"Проверено способов: {progress.StrategyIndex} из {progress.StrategyCount}";
                if (progress.CompletedResult != null)
                {
                    AddLiveResult(progress.CompletedResult, displayName);
                }
                break;
        }

        TestElapsedText = "Прошло " + FormatDuration(progress.Elapsed);
        OnPropertyChanged(nameof(TestPercentText));
        OnPropertyChanged(nameof(TestHeadline));
        OnPropertyChanged(nameof(TestCurrentName));
        OnPropertyChanged(nameof(TestDetailText));
        OnPropertyChanged(nameof(TestCompletedCountText));
    }

    private void AddLiveResult(StrategyTestResult result, string displayName)
    {
        LiveLineVm line;
        if (!string.IsNullOrWhiteSpace(result.LaunchError))
        {
            line = new LiveLineVm
            {
                Text = displayName + " — winws.exe не запустился",
                Foreground = UiPalette.Brush("#FF8D99"),
                Glyph = "!"
            };
        }
        else
        {
            line = new LiveLineVm
            {
                Text = $"{displayName} — {result.HttpOk} из {result.UrlChecks} HTTP/TLS, ping {result.PingOk} из {result.PingTotal}",
                Foreground = UiPalette.StatusForeground(result.Health),
                Glyph = result.Health == StrategyHealth.Works ? "✓" : "•"
            };
        }

        LiveLines.Insert(0, line);
        while (LiveLines.Count > 6)
        {
            LiveLines.RemoveAt(LiveLines.Count - 1);
        }

        OnPropertyChanged(nameof(HasLiveLines));
    }

    private void SetLastRun(TestRunResult run)
    {
        var results = run.Report.Results;
        _lastRunTitle = results.Count == 1 ? "Способ проверен" : "Проверка завершена";
        var best = results.FirstOrDefault(r => string.Equals(r.StrategyFileName, run.BestStrategyFileName, StringComparison.OrdinalIgnoreCase));
        if (best == null)
        {
            _lastRunSummary = results.Count == 1
                ? "winws.exe не смог запуститься. Подробности — в журнале."
                : "Ни один способ не смог запуститься. Подробности — в журнале.";
        }
        else
        {
            var display = ResolveStrategyName(best.StrategyFileName) ?? best.StrategyFileName;
            _lastRunSummary = results.Count == 1
                ? $"{display}: {best.HttpOk} из {best.UrlChecks} HTTP/TLS-проверок, Ping {best.PingOk} из {best.PingTotal}."
                : $"Лучший результат: {display} — {best.HttpOk} из {best.UrlChecks} HTTP/TLS-проверок. Успешно проверено способов: {results.Count(r => string.IsNullOrWhiteSpace(r.LaunchError))} из {results.Count}.";
        }

        var failed = results.Count(r => !string.IsNullOrWhiteSpace(r.LaunchError));
        _lastRunMeta = $"Отчёт: {run.Report.FileName}  ·  {FormatDuration(run.Duration)}" + (failed > 0 ? $"  ·  ошибок запуска: {failed}" : string.Empty);
        RaiseTestingProperties();
    }

    private void BuildReports()
    {
        Reports.Clear();
        for (var i = 0; i < _reports.Reports.Count; i++)
        {
            var report = _reports.Reports[i];
            Reports.Add(new ReportItemVm(report, ResolveStrategyName, i == 0));
        }

        OnPropertyChanged(nameof(HasReports));
        OnPropertyChanged(nameof(ReportsButtonSummary));
    }

    private void BuildTargetGroups()
    {
        TargetGroups.Clear();
        var palette = new Dictionary<string, (string Accent, string Background)>(StringComparer.OrdinalIgnoreCase)
        {
            ["Discord"] = ("#93A7FF", "#1D2B51"),
            ["YouTube"] = ("#FF8D99", "#40212A"),
            ["Google"] = ("#FFD166", "#3D321B"),
            ["Cloudflare"] = ("#FFA657", "#3E2B1C")
        };
        foreach (var group in _targets.GroupBy(t => t.Group))
        {
            var colors = palette.TryGetValue(group.Key, out var found) ? found : ("#7DDCFF", "#17394A");
            var hosts = string.Join("  ·  ", group.Select(t => t.Host).Distinct(StringComparer.OrdinalIgnoreCase));
            TargetGroups.Add(new TargetGroupVm
            {
                Name = group.Key,
                CountText = $"{group.Count()} {UiPalette.Plural(group.Count(), "цель", "цели", "целей")}",
                HostsLine = hosts,
                AccentBrush = UiPalette.Brush(colors.Item1),
                AccentBackground = UiPalette.Brush(colors.Item2)
            });
        }
    }

    private string? ResolveStrategyName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        return _all.FirstOrDefault(i => i.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase))?.DisplayName
               ?? _board.Evaluations.FirstOrDefault(e => e.Strategy.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase))?.Strategy.DisplayName
               ?? Path.GetFileNameWithoutExtension(fileName);
    }

    private bool ResolveExisting(string? fileName)
    {
        return !string.IsNullOrWhiteSpace(fileName) && _all.Any(i => i.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
    }

    private void OnConnectionStateChanged(ConnectionChangedEventArgs args)
    {
        if (!_dispatcher.CheckAccess())
        {
            try
            {
                _dispatcher.BeginInvoke(new Action(() => OnConnectionStateChanged(args)));
            }
            catch
            {
            }

            return;
        }

        _connection = args.Snapshot;
        if (!string.IsNullOrWhiteSpace(args.Message))
        {
            _lastError = args.Message;
        }

        RaiseConnectionUi();
        OnPropertyChanged(nameof(ActiveDisplayName));
    }

    private void OnLoggerLine(string line)
    {
        if (!_dispatcher.CheckAccess())
        {
            try
            {
                _dispatcher.BeginInvoke(new Action(() => AppendLog(line)));
            }
            catch
            {
            }

            return;
        }

        AppendLog(line);
    }

    private void AppendLog(string line)
    {
        _logBuffer.Append(line).Append(Environment.NewLine);
        if (_logBuffer.Length > 140000)
        {
            _logBuffer.Remove(0, _logBuffer.Length - 100000);
        }

        LogText = _logBuffer.ToString();
    }

    private void LoadInitialLog()
    {
        try
        {
            if (!File.Exists(_logger.LogFilePath))
            {
                return;
            }

            using var stream = new FileStream(_logger.LogFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var text = reader.ReadToEnd();
            _logBuffer.Append(text);
            if (_logBuffer.Length > 140000)
            {
                _logBuffer.Remove(0, _logBuffer.Length - 100000);
            }

            _logText = _logBuffer.ToString();
        }
        catch
        {
        }
    }

    private void SaveState()
    {
        AppStateStore.Save(_paths.StateFile, _state);
    }

    private static string FormatDuration(TimeSpan duration)
    {
        return duration.TotalHours >= 1
            ? duration.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
            : duration.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
    }

    private static string Shorten(string text, int maxLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var single = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return single.Length <= maxLength ? single : single[..(maxLength - 1)] + "…";
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
