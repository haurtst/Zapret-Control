using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Media;
using ZapretControl.App.Services;
using ZapretControl.Core;

namespace ZapretControl.App.ViewModels;

public sealed class DiagnosticItemVm
{
    public required string Title { get; init; }
    public required string Detail { get; init; }
    public required string Badge { get; init; }
    public required Brush Accent { get; init; }
    public required Brush Background { get; init; }
}

public sealed partial class MainViewModel
{
    private readonly ZapretManagementService _management = new();
    private GameFilterSettings _gameFilter = new();
    private string _gameFilterTcpInput = GameFilterSettings.DefaultRange;
    private string _gameFilterUdpInput = GameFilterSettings.DefaultRange;
    private string _youtubeWsMode = ZapretSettingsStore.DefaultYoutubeWsMode;
    private bool _autoUpdateEnabled;
    private IpsetFilterStatus _ipsetStatus = IpsetFilterStatus.Any;
    private string _serviceCheckText = string.Empty;
    private string _hostsCheckMessage = "Проверка ещё не выполнялась. Нажмите «Проверить hosts».";
    private bool _hostsNeedsUpdate;
    private bool _hasHostsCheck;
    private string _diagnosticsSummary = "Диагностика ещё не запускалась.";
    private string? _discordFakeCurrent;
    private string? _gameFakeCurrent;
    private FakeFileInfo? _selectedReplacementFake;
    private bool _replaceGameFake;

    public event Action? ExitRequested;

    public ObservableCollection<DiagnosticItemVm> DiagnosticResults { get; } = new();
    public ObservableCollection<FakeFileInfo> FakeFiles { get; } = new();

    public bool HasDiagnosticResults => DiagnosticResults.Count > 0;
    public string DiagnosticsSummary => _diagnosticsSummary;

    // ----- Служба Windows -----
    public bool CanManageServices => IsAdmin && !_isBusy && !_isInstallingUpdate;
    public string ServiceInstallButtonText => _connections.QueryService().Exists ? "Переустановить службу" : "Установить службу";
    public string ServiceCheckButtonText => _isBusy ? "Выполняется…" : "Проверить статус";
    public string ServiceCheckText
    {
        get
        {
            var info = _connections.QueryService();
            var service = info.Exists ? info.State switch
            {
                WindowsServiceState.Running => "работает",
                WindowsServiceState.Stopped => "остановлена",
                WindowsServiceState.StartPending => "запускается",
                WindowsServiceState.StopPending => "останавливается",
                _ => "состояние неизвестно"
            } : "не установлена";
            var process = Process.GetProcessesByName("winws2").Any() || Process.GetProcessesByName("winws").Any();
            var driver = Process.Start(new ProcessStartInfo("sc.exe", "query WinDivert") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }) is { } p
                ? ReadAndDisposeSC(p).Contains("RUNNING", StringComparison.OrdinalIgnoreCase) : false;
            var text = $"Служба zapret: {service}.  Процесс winws: {(process ? "запущен" : "не запущен")}.  Драйвер WinDivert: {(driver ? "загружен" : "не загружен")}.";
            return string.IsNullOrEmpty(_serviceCheckText) ? text : text + "  Проверено " + _serviceCheckText + ".";
        }
    }

    private static string ReadAndDisposeSC(Process process)
    {
        using (process)
        {
            var text = process.StandardOutput.ReadToEnd();
            process.WaitForExit(2000);
            return text;
        }
    }

    public void CheckServiceStatus()
    {
        _serviceCheckText = DateTime.Now.ToString("HH:mm:ss");
        _logger.Info("Проверка статуса служб: " + ServiceCheckText);
        RaiseManagementProperties();
        ShowToast("Статус обновлён. " + ServiceCheckText);
    }

    public async Task InstallSelectedAsServiceAsync()
    {
        if (!CanManageServices) { ShowToast(IsAdmin ? "Дождитесь завершения текущей операции." : "Для установки службы нужны права администратора.", true); return; }
        var strategy = _selectedItem?.Strategy;
        if (strategy == null) { ShowToast("Сначала выберите способ во вкладке «Подключение».", true); return; }
        if (!string.IsNullOrWhiteSpace(strategy.ParseWarning)) { ShowToast("Способ не разобран: " + strategy.ParseWarning, true); return; }
        _isBusy = true;
        _busyAction = "installing-service";
        RaiseBusyProperties();
        RaiseConnectionUi();
        RaiseManagementProperties();
        try
        {
            var manager = new WindowsServiceManager();
            // Проверяем право CREATE_SERVICE до остановки активного подключения:
            // при нехватке прав текущий обход продолжает работать без изменений.
            manager.EnsureServiceCreationAccess();
            _logger.Info($"Установка службы zapret для способа «{strategy.DisplayName}»…");
            _connections.Shutdown();
            _connection = ConnectionSnapshot.None;
            var cleanup = await manager.RemoveZapretServicesAsync();
            _logger.Info("Перед установкой службы: " + cleanup.ToLogString());
            await manager.InstallServiceAsync(strategy);
            _connection = _connections.RefreshFromSystem(false);
            _logger.Ok($"Служба zapret установлена и запущена со способом «{strategy.DisplayName}». Автозапуск включён.");
            ShowToast($"Служба zapret установлена: {strategy.DisplayName}. Теперь она запускается автоматически вместе с Windows.");
        }
        catch (Exception ex)
        {
            _logger.Error("Не удалось установить службу zapret: " + ex.Message);
            ShowToast("Не удалось установить службу: " + ex.Message, true);
        }
        finally
        {
            _isBusy = false;
            _busyAction = null;
            RaiseBusyProperties();
            RaiseConnectionUi();
            RaiseManagementProperties();
            RaiseSummaryProperties();
        }
    }

    // ----- Game Filter -----
    public bool IsGameFilterDisabled => _gameFilter.Mode == GameFilterMode.Disabled;
    public bool IsGameFilterAll => _gameFilter.Mode == GameFilterMode.All;
    public bool IsGameFilterTcp => _gameFilter.Mode == GameFilterMode.Tcp;
    public bool IsGameFilterUdp => _gameFilter.Mode == GameFilterMode.Udp;
    public string GameFilterSummary => _gameFilter.ModeLabel + (_gameFilter.Mode == GameFilterMode.Disabled ? string.Empty : $"  ·  TCP {_gameFilter.EffectiveTcpRange}, UDP {_gameFilter.EffectiveUdpRange}");
    public string GameFilterDescription => "Меняет порты, к которым применяется обход в игровом фильтре. Для применения к активному подключению переподключите способ или службу.";
    public string GameFilterTcpInput { get => _gameFilterTcpInput; set { if (_gameFilterTcpInput != value) { _gameFilterTcpInput = value; OnPropertyChanged(); } } }
    public string GameFilterUdpInput { get => _gameFilterUdpInput; set { if (_gameFilterUdpInput != value) { _gameFilterUdpInput = value; OnPropertyChanged(); } } }

    public void ApplyGameFilterSettings(GameFilterMode mode)
    {
        if (!IsAdmin) { ShowToast("Нужны права администратора.", true); return; }
        try
        {
            ZapretSettingsStore.SaveGameFilter(_paths.RootPath, mode, _gameFilterTcpInput, _gameFilterUdpInput);
            var loaded = ZapretSettingsStore.LoadGameFilter(_paths.RootPath);
            _gameFilter = loaded;
            _gameFilterTcpInput = loaded.TcpRange;
            _gameFilterUdpInput = loaded.UdpRange;
            _logger.Ok("Game Filter: " + GameFilterSummary + ". Новые параметры учтены в способах.");
            ReloadData(_selectedItem?.FileName);
            RaiseManagementProperties();
            ShowToast("Game Filter сохранён: " + GameFilterSummary + ". Переподключите способ для применения.");
        }
        catch (ArgumentException ex)
        {
            ShowToast(ex.Message, true);
        }
        catch (Exception ex)
        {
            _logger.Error("Не удалось сохранить Game Filter: " + ex.Message);
            ShowToast("Не удалось сохранить Game Filter: " + ex.Message, true);
        }
    }

    public void ApplyGameFilterMode(string tag)
    {
        var mode = tag switch { "all" => GameFilterMode.All, "tcp" => GameFilterMode.Tcp, "udp" => GameFilterMode.Udp, _ => GameFilterMode.Disabled };
        ApplyGameFilterSettings(mode);
    }

    public void SaveGameFilterRanges() => ApplyGameFilterSettings(_gameFilter.Mode);

    // ----- YouTube WS -----
    public bool IsYoutubeWsDisabled => _youtubeWsMode == "disabled";
    public bool IsYoutubeWsDisorder => _youtubeWsMode == "ws-disorder";
    public bool IsYoutubeWsDisorder2 => _youtubeWsMode == "ws-disorder2";
    public bool IsYoutubeWsFake => _youtubeWsMode == "ws-fake";
    public string YoutubeWsSummary => _youtubeWsMode switch
    {
        "disabled" => "Выключен",
        "ws-disorder" => "ws-disorder · рекомендуется",
        "ws-disorder2" => "ws-disorder2",
        "ws-fake" => "ws-fake",
        _ => _youtubeWsMode
    };
    public string YoutubeWsDescription => "Профиль YouTube WS для Googlevideo: меняет действия для TLS ClientHello. После смены режима переподключите способ.";

    public void SetYoutubeWsMode(string mode)
    {
        if (!IsAdmin) { ShowToast("Нужны права администратора.", true); return; }
        try
        {
            ZapretSettingsStore.SaveYoutubeWsMode(_paths.RootPath, mode);
            _youtubeWsMode = ZapretSettingsStore.LoadYoutubeWsMode(_paths.RootPath);
            _logger.Ok("YouTube WS: выбран режим " + _youtubeWsMode + ". Аргументы способов перечитаны.");
            ReloadData(_selectedItem?.FileName);
            RaiseManagementProperties();
            ShowToast("YouTube WS: " + YoutubeWsSummary + ". Переподключите способ для применения.");
        }
        catch (Exception ex)
        {
            _logger.Error("Не удалось изменить YouTube WS: " + ex.Message);
            ShowToast("Не удалось изменить YouTube WS: " + ex.Message, true);
        }
    }

    // ----- Автопроверка обновлений -----
    public bool AutoUpdateEnabled => _autoUpdateEnabled;
    public string AutoUpdateSummary => _autoUpdateEnabled ? "Включена · при запуске и каждые 6 часов" : "Выключена · только ручная проверка";
    public string AutoUpdateToggleText => _autoUpdateEnabled ? "Выключить автопроверку" : "Включить автопроверку";

    public void ToggleAutoUpdate()
    {
        if (!IsAdmin) { ShowToast("Нужны права администратора.", true); return; }
        try
        {
            _autoUpdateEnabled = !_autoUpdateEnabled;
            ZapretSettingsStore.SetAutoUpdateEnabled(_paths.RootPath, _autoUpdateEnabled);
            if (_autoUpdateEnabled) _updateAutoTimer.Start(); else _updateAutoTimer.Stop();
            _logger.Ok("Автоматическая проверка обновлений " + (_autoUpdateEnabled ? "включена." : "выключена."));
            RaiseManagementProperties();
            RaiseUpdateUi();
            ShowToast(_autoUpdateEnabled ? "Автопроверка обновлений включена." : "Автопроверка обновлений выключена. Ручная проверка доступна всегда.");
        }
        catch (Exception ex)
        {
            _autoUpdateEnabled = ZapretSettingsStore.IsAutoUpdateEnabled(_paths.RootPath);
            ShowToast("Не удалось изменить автопроверку: " + ex.Message, true);
        }
    }

    // ----- IPSet -----
    public bool IsIpsetLoaded => _ipsetStatus == IpsetFilterStatus.Loaded;
    public bool IsIpsetNone => _ipsetStatus == IpsetFilterStatus.None;
    public bool IsIpsetAny => _ipsetStatus == IpsetFilterStatus.Any;
    public string IpsetSummary => _ipsetStatus switch { IpsetFilterStatus.Loaded => "Загружен · фильтр по IP активен", IpsetFilterStatus.None => "none · заглушка 203.0.113.113/32", _ => "any · пустой список, без фильтра по IP" };
    public string IpsetDescription => "Как пункт 5 service.bat: loaded использует полный список, none — заглушку, any — пустой файл. Перед переключением полный список сохраняется в ipset-all.txt.backup.";

    public async Task SetIpsetModeAsync(string mode)
    {
        if (_isBusy) return;
        if (!IsAdmin) { ShowToast("Нужны права администратора.", true); return; }
        var target = mode switch { "loaded" => IpsetFilterStatus.Loaded, "none" => IpsetFilterStatus.None, _ => IpsetFilterStatus.Any };
        if (target == _ipsetStatus) return;
        _isBusy = true; _busyAction = "ipset-mode"; RaiseBusyProperties(); RaiseManagementProperties();
        try
        {
            var result = ZapretManagementService.SwitchIpset(_paths.RootPath, target);
            _ipsetStatus = result;
            _logger.Ok("IPSet Filter переключён: " + IpsetSummary + ". Переподключите способ для применения.");
            ShowToast("IPSet: " + IpsetSummary + ". Переподключите способ.");
        }
        catch (Exception ex)
        {
            _logger.Error("Не удалось переключить IPSet: " + ex.Message);
            ShowToast("Не удалось переключить IPSet: " + ex.Message, true);
        }
        finally
        {
            _isBusy = false; _busyAction = null; RaiseBusyProperties(); RaiseManagementProperties();
        }
        await Task.CompletedTask;
    }

    public async Task UpdateIpsetAsync()
    {
        if (_isBusy) return;
        if (!IsAdmin) { ShowToast("Нужны права администратора.", true); return; }
        _isBusy = true; _busyAction = "ipset-update"; _lastError = null; RaiseBusyProperties(); RaiseManagementProperties();
        try
        {
            _logger.Info("Обновление ipset-all из официального репозитория Flowseal…");
            var result = await _management.UpdateIpsetAsync(_paths.RootPath, _extensionsCts.Token);
            _ipsetStatus = ZapretSettingsStore.GetIpsetStatus(_paths.RootPath);
            _logger.Ok($"ipset-all обновлён: {result.LineCount} строк. Режим: {IpsetSummary}." + (result.ResetToLoaded ? $" Предыдущий режим {result.PreviousStatus} заменён на loaded." : string.Empty));
            ShowToast($"IPSet обновлён: {result.LineCount} строк. Режим фильтра — loaded." + (result.ResetToLoaded ? " Переподключите способ." : string.Empty));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Error("Не удалось обновить IPSet: " + ex.Message);
            ShowToast("Не удалось обновить IPSet: " + ex.Message + " Текущий файл не изменён.", true);
        }
        finally
        {
            _isBusy = false; _busyAction = null; RaiseBusyProperties(); RaiseManagementProperties();
        }
    }

    // ----- Hosts -----
    public string HostsCheckMessage => _hostsCheckMessage;
    public bool HostsNeedsUpdate => _hasHostsCheck && _hostsNeedsUpdate;
    public bool HostsUpToDate => _hasHostsCheck && !_hostsNeedsUpdate;
    public string HostsDownloadedPath => Path.Combine(_paths.DataDirectory, "hosts-update.txt");

    public async Task CheckHostsAsync()
    {
        if (_isBusy) return;
        _isBusy = true; _busyAction = "hosts-check"; RaiseBusyProperties(); RaiseManagementProperties();
        try
        {
            _logger.Info("Проверка hosts по официальному файлу Flowseal…");
            var result = await _management.CheckHostsAsync(_paths, _extensionsCts.Token);
            _hasHostsCheck = true;
            _hostsNeedsUpdate = result.Outcome == HostsCheckOutcome.NeedsUpdate;
            _hostsCheckMessage = result.Message;
            _logger.Ok("hosts: " + result.Message + (result.Outcome == HostsCheckOutcome.NeedsUpdate ? " Скачанный файл: " + result.DownloadedPath : string.Empty));
            ShowToast(result.Outcome == HostsCheckOutcome.UpToDate ? "hosts актуален." : "hosts требует обновления. Откройте скачанный и системный файлы.", result.Outcome == HostsCheckOutcome.NeedsUpdate);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _hasHostsCheck = false; _hostsNeedsUpdate = false;
            _hostsCheckMessage = "Не удалось проверить hosts: " + ex.Message;
            _logger.Warn(_hostsCheckMessage);
            ShowToast(_hostsCheckMessage, true);
        }
        finally
        {
            _isBusy = false; _busyAction = null; RaiseBusyProperties(); RaiseManagementProperties();
        }
    }

    public void OpenDownloadedHosts() => StartNotepad(HostsDownloadedPath);
    public void OpenSystemHosts() => StartNotepad(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts"));
    private void StartNotepad(string file)
    {
        try
        {
            if (!File.Exists(file)) { ShowToast("Файл не найден: " + file, true); return; }
            Process.Start(new ProcessStartInfo("notepad.exe", "\"" + file + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { ShowToast("Не удалось открыть файл: " + ex.Message, true); }
    }

    // ----- Active fakes -----
    public string ActiveDiscordFakeText => _discordFakeCurrent == null ? "Текущий: соответствующий файл не найден" : "Текущий: " + _discordFakeCurrent;
    public string ActiveGameFakeText => _gameFakeCurrent == null ? "Текущий: соответствующий файл не найден" : "Текущий: " + _gameFakeCurrent;
    public string FakeFilesSummary => $"Доступно файлов-заменителей: {FakeFiles.Count}. Это содержимое bin\\*.bin, кроме ACTIVE_*.";
    public FakeFileInfo? SelectedReplacementFake { get => _selectedReplacementFake; set { if (!Equals(_selectedReplacementFake, value)) { _selectedReplacementFake = value; OnPropertyChanged(); RaiseManagementProperties(); } } }
    public bool ReplaceGameFake { get => _replaceGameFake; set { if (_replaceGameFake != value) { _replaceGameFake = value; OnPropertyChanged(); RaiseManagementProperties(); } } }
    public bool ReplaceDiscordFake => !_replaceGameFake;
    public bool CanApplyFakeReplacement => IsAdmin && !_isBusy && _selectedReplacementFake != null;

    public void ApplyFakeReplacement()
    {
        if (_isBusy) return;
        if (!IsAdmin) { ShowToast("Нужны права администратора.", true); return; }
        if (_selectedReplacementFake == null) { ShowToast("Выберите файл-заменитель из списка.", true); return; }
        try
        {
            var target = _replaceGameFake ? "ACTIVE_GAME_UDP.bin (GameFilter UDP)" : "ACTIVE_DISCORD_UDP.bin (Discord UDP)";
            var source = ZapretManagementService.ReplaceFake(_paths.RootPath, _replaceGameFake, _selectedReplacementFake.FileName);
            _logger.Ok($"Активный фейк {target} заменён на bin\\{source}. Перезапустите обход или службу для применения.");
            RefreshManagementState();
            ShowToast($"{target} заменён на {source}. Перезапустите обход или службу.");
        }
        catch (Exception ex)
        {
            _logger.Error("Не удалось заменить активный фейк: " + ex.Message);
            ShowToast("Не удалось заменить фейк: " + ex.Message, true);
        }
    }

    // ----- Диагностика, тесты, кэш Discord -----
    public async Task RunDiagnosticsAsync()
    {
        if (_isBusy) return;
        _isBusy = true; _busyAction = "diagnostics"; RaiseBusyProperties(); RaiseManagementProperties();
        try
        {
            _logger.Info("Запуск диагностики zapret…");
            var checks = await ZapretManagementService.RunDiagnosticsAsync(_paths, IsAdmin, _extensionsCts.Token);
            DiagnosticResults.Clear();
            foreach (var check in checks.OrderBy(c => c.Severity == DiagnosticSeverity.Error ? 0 : c.Severity == DiagnosticSeverity.Warning ? 1 : c.Severity == DiagnosticSeverity.Info ? 3 : 2))
            {
                var (brush, bg, badge) = check.Severity switch
                {
                    DiagnosticSeverity.Ok => ("#68F0B4", "#163D32", "OK"),
                    DiagnosticSeverity.Warning => ("#FFD166", "#3D321A", "!"),
                    DiagnosticSeverity.Error => ("#FF8D99", "#3F2029", "✕"),
                    _ => ("#8FC7FF", "#172D48", "i")
                };
                DiagnosticResults.Add(new DiagnosticItemVm { Title = check.Title, Detail = check.Detail, Badge = badge, Accent = UiPalette.Brush(brush), Background = UiPalette.Brush(bg) });
            }

            var errors = checks.Count(c => c.Severity == DiagnosticSeverity.Error);
            var warnings = checks.Count(c => c.Severity == DiagnosticSeverity.Warning);
            _diagnosticsSummary = errors == 0 && warnings == 0
                ? $"Проверок: {checks.Count}. Проблем не обнаружено."
                : $"Проверок: {checks.Count}. Ошибок: {errors}, предупреждений: {warnings}.";
            _logger.Ok("Диагностика завершена. " + _diagnosticsSummary);
            ShowToast("Диагностика завершена. " + _diagnosticsSummary, errors > 0);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _diagnosticsSummary = "Диагностика не выполнена: " + ex.Message;
            _logger.Error(_diagnosticsSummary);
            ShowToast(_diagnosticsSummary, true);
        }
        finally
        {
            _isBusy = false; _busyAction = null; RaiseBusyProperties(); RaiseManagementProperties();
        }
    }

    public bool HasConfigurationTestsScript => File.Exists(Path.Combine(_paths.RootPath, ZapretManagementService.ConfigTestsScriptRelativePath));

    public void LaunchConfigurationTests()
    {
        if (!IsAdmin) { ShowToast("Для запуска тестов конфигурации нужны права администратора.", true); return; }
        var script = Path.Combine(_paths.RootPath, ZapretManagementService.ConfigTestsScriptRelativePath);
        if (!File.Exists(script)) { ShowToast("Скрипт тестов не найден: " + script, true); return; }
        try
        {
            _logger.Info("Запуск оригинальных тестов конфигурации zapret в отдельном окне PowerShell…");
            Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\"") { UseShellExecute = true, WorkingDirectory = _paths.RootPath });
            ShowToast("Тесты конфигурации запущены в отдельном окне PowerShell.");
        }
        catch (Exception ex)
        {
            _logger.Error("Не удалось запустить тесты конфигурации: " + ex.Message);
            ShowToast("Не удалось запустить тесты: " + ex.Message, true);
        }
    }

    public async Task ClearDiscordCacheAsync()
    {
        if (_isBusy) return;
        if (!IsAdmin) { ShowToast("Нужны права администратора.", true); return; }
        _isBusy = true; _busyAction = "discord-cache"; RaiseBusyProperties(); RaiseManagementProperties();
        try
        {
            _logger.Info("Очистка кэша Discord по запросу пользователя…");
            var messages = await ZapretManagementService.ClearDiscordCacheAsync(_extensionsCts.Token);
            foreach (var message in messages) _logger.Info("Кэш Discord: " + message);
            var errors = messages.Count(m => m.Contains("ошибка", StringComparison.OrdinalIgnoreCase) || m.Contains("не удалось", StringComparison.OrdinalIgnoreCase));
            ShowToast(errors > 0 ? "Очистка кэша завершилась с замечаниями. Подробности в журнале." : "Кэш Discord очищен. При необходимости запустите Discord заново.", errors > 0);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Error("Не удалось очистить кэш Discord: " + ex.Message);
            ShowToast("Не удалось очистить кэш Discord: " + ex.Message, true);
        }
        finally
        {
            _isBusy = false; _busyAction = null; RaiseBusyProperties(); RaiseManagementProperties();
        }
    }

    public void RaiseExitRequested() => ExitRequested?.Invoke();
    public void RequestOpenTestPage() => OpenTestPageRequested?.Invoke();
    public event Action? OpenTestPageRequested;

    public void RefreshManagementState()
    {
        _gameFilter = ZapretSettingsStore.LoadGameFilter(_paths.RootPath);
        _gameFilterTcpInput = _gameFilter.TcpRange;
        _gameFilterUdpInput = _gameFilter.UdpRange;
        _youtubeWsMode = ZapretSettingsStore.LoadYoutubeWsMode(_paths.RootPath);
        _autoUpdateEnabled = ZapretSettingsStore.IsAutoUpdateEnabled(_paths.RootPath);
        _ipsetStatus = ZapretSettingsStore.GetIpsetStatus(_paths.RootPath);
        var fakes = ZapretManagementService.InspectFakes(_paths.RootPath);
        _discordFakeCurrent = fakes.DiscordFile;
        _gameFakeCurrent = fakes.GameFile;
        FakeFiles.Clear();
        foreach (var fake in fakes.FakeFiles) FakeFiles.Add(fake);
        if (_selectedReplacementFake != null)
        {
            _selectedReplacementFake = FakeFiles.FirstOrDefault(f => f.FileName.Equals(_selectedReplacementFake.FileName, StringComparison.OrdinalIgnoreCase));
            OnPropertyChanged(nameof(SelectedReplacementFake));
        }
        RaiseManagementProperties();
    }

    private void RaiseManagementProperties()
    {
        foreach (var name in new[]
                 {
                     nameof(CanManageServices), nameof(ServiceInstallButtonText), nameof(ServiceCheckButtonText), nameof(ServiceCheckText), nameof(ServiceSummaryText), nameof(ServiceDescription),
                     nameof(IsGameFilterDisabled), nameof(IsGameFilterAll), nameof(IsGameFilterTcp), nameof(IsGameFilterUdp), nameof(GameFilterSummary), nameof(GameFilterDescription), nameof(GameFilterTcpInput), nameof(GameFilterUdpInput),
                     nameof(IsYoutubeWsDisabled), nameof(IsYoutubeWsDisorder), nameof(IsYoutubeWsDisorder2), nameof(IsYoutubeWsFake), nameof(YoutubeWsSummary), nameof(YoutubeWsDescription),
                     nameof(AutoUpdateEnabled), nameof(AutoUpdateSummary), nameof(AutoUpdateToggleText),
                     nameof(IsIpsetLoaded), nameof(IsIpsetNone), nameof(IsIpsetAny), nameof(IpsetSummary), nameof(IpsetDescription),
                     nameof(HostsCheckMessage), nameof(HostsNeedsUpdate), nameof(HostsUpToDate), nameof(HostsDownloadedPath),
                     nameof(ActiveDiscordFakeText), nameof(ActiveGameFakeText), nameof(FakeFilesSummary), nameof(SelectedReplacementFake), nameof(ReplaceGameFake), nameof(ReplaceDiscordFake), nameof(CanApplyFakeReplacement),
                     nameof(HasDiagnosticResults), nameof(DiagnosticsSummary), nameof(HasConfigurationTestsScript), nameof(UpdateAutoText), nameof(UpdateHeadline)
                 })
        {
            OnPropertyChanged(name);
        }
    }
}
