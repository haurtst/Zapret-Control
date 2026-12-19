using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Threading;
using ZapretControl.App.Services;
using ZapretControl.Core;

namespace ZapretControl.App.ViewModels;

public sealed partial class MainViewModel
{
    private UpdateService _updateService = null!;
    private DispatcherTimer _updateAutoTimer = null!;
    private DispatcherTimer _pingAutoTimer = null!;
    private readonly CancellationTokenSource _extensionsCts = new();
    private readonly Dictionary<string, PingTargetVm> _pingTargets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PingGroupVm> _pingGroupsByTarget = new(StringComparer.OrdinalIgnoreCase);
    private bool _isCheckingUpdates;
    private UpdateCheckResult? _updateResult;
    private DateTime? _updateLastCheckTime;
    private string? _notifiedUpdateVersion;
    private bool _isPinging;
    private bool _pingPageActive;
    private CancellationTokenSource? _pingCts;
    private DateTime? _lastPingCheck;
    private bool _previewPings;
    private bool _extensionsShutdown;
    private bool _isInstallingUpdate;
    private string _updateInstallStage = string.Empty;
    private double _updateInstallPercent;
    private CancellationTokenSource? _updateInstallCts;

    public ObservableCollection<PingGroupVm> PingGroups { get; } = new();

    public string InstalledZapretVersion { get; private set; } = "неизвестно";
    public string AppTitleWithVersion => "Zapret Control 1.4";
    public string UpdateAutoText => _autoUpdateEnabled
        ? "Автопроверка: при запуске и каждые 6 часов, в том числе когда окно свёрнуто в трей."
        : "Автопроверка выключена — доступна только ручная проверка.";

    // ----- Обновления zapret -----

    public bool IsCheckingUpdates => _isCheckingUpdates;
    public bool CanCheckUpdates => !_isCheckingUpdates && !_isInstallingUpdate;
    public string UpdateCheckButtonText => _isCheckingUpdates ? "Проверяем…" : "Проверить сейчас";
    public bool IsUpdateAvailable => _updateResult?.Success == true && _updateResult.IsUpdateAvailable;
    public bool IsUpdateUpToDate => _updateResult?.Success == true && !_updateResult.IsUpdateAvailable && !_updateResult.IsLocalNewer;
    public bool IsLocalVersionNewer => _updateResult?.Success == true && _updateResult.IsLocalNewer;
    public bool HasUpdateError => _updateResult is { Success: false };
    public bool HasUpdateResult => _updateResult is { Success: true };
    public bool UpdateBannerVisible => IsUpdateAvailable;
    public string LatestZapretVersion => _updateResult?.Success == true ? _updateResult.LatestVersion ?? "—" : "—";
    public bool IsInstallingUpdate => _isInstallingUpdate;
    public bool CanInstallUpdate => IsUpdateAvailable && !_isInstallingUpdate && !_isBusy && !_isCheckingUpdates && IsAdmin
                                    && _updateResult != null
                                    && UpdateInstaller.SelectWindowsArchive(_updateResult) != null
                                    && UpdateInstaller.GetSupportedDigest(UpdateInstaller.SelectWindowsArchive(_updateResult)!) != null;
    public string UpdateInstallButtonText => _isInstallingUpdate ? "Установка…" : IsUpdateAvailable ? "Скачать и установить" : "Установлено";
    public string UpdateInstallStageText => _updateInstallStage;
    public double UpdateInstallPercent => _updateInstallPercent;
    public string UpdateInstallPercentText => Math.Round(_updateInstallPercent).ToString(CultureInfo.InvariantCulture) + "%";
    public string UpdateBannerTitle => _isInstallingUpdate ? $"Устанавливаем zapret {LatestZapretVersion}" : $"Доступно обновление zapret {LatestZapretVersion}";
    public string UpdateBannerText => _isInstallingUpdate
        ? $"{UpdateInstallStageText}  {UpdateInstallPercentText}"
        : $"Установлена версия {InstalledZapretVersion}. В официальном репозитории уже вышла {LatestZapretVersion}.";
    public string UpdateHeadline
    {
        get
        {
            if (_isInstallingUpdate) return "Устанавливаем обновление…";
            if (_isCheckingUpdates) return "Проверяем обновления…";
            if (_updateResult == null) return "Проверка ещё не выполнялась";
            if (!_updateResult.Success) return "Не удалось проверить обновления";
            if (_updateResult.IsUpdateAvailable) return "Доступно обновление";
            if (_updateResult.IsLocalNewer) return "Установлена версия новее опубликованной";
            return "Установлена последняя версия";
        }
    }

    public string UpdateSubtitle
    {
        get
        {
            if (_isInstallingUpdate)
            {
                return UpdateInstallStageText + "  ·  " + UpdateInstallPercentText;
            }

            if (_isCheckingUpdates)
            {
                return "Обращаемся к официальному репозиторию Flowseal/zapret-discord-youtube…";
            }

            if (_updateResult == null)
            {
                return "Приложение проверит последний релиз автоматически при запуске.";
            }

            if (!_updateResult.Success)
            {
                return _updateResult.Error ?? "Неизвестная ошибка сети.";
            }

            if (_updateResult.IsUpdateAvailable)
            {
                return $"В официальном репозитории опубликована версия {LatestZapretVersion}, у вас установлена {InstalledZapretVersion}.";
            }

            if (_updateResult.IsLocalNewer)
            {
                return $"Установлена {InstalledZapretVersion}, а последний опубликованный релиз — {LatestZapretVersion}.";
            }

            return $"Версия {InstalledZapretVersion} совпадает с последним релизом автора.";
        }
    }

    public Brush UpdateStatusBrush
    {
        get
        {
            if (_isInstallingUpdate) return UiPalette.Brush("#7DDCFF");
            if (_isCheckingUpdates) return UiPalette.Brush("#7DDCFF");
            if (_updateResult == null) return UiPalette.Brush("#879AB6");
            if (!_updateResult.Success) return UiPalette.Brush("#FF8D99");
            if (_updateResult.IsUpdateAvailable) return UiPalette.Brush("#FFD166");
            if (_updateResult.IsLocalNewer) return UiPalette.Brush("#7DDCFF");
            return UiPalette.Brush("#68F0B4");
        }
    }

    public Brush UpdateStatusBackground
    {
        get
        {
            if (_isInstallingUpdate) return UiPalette.Brush("#16394A");
            if (_isCheckingUpdates) return UiPalette.Brush("#16394A");
            if (_updateResult == null) return UiPalette.Brush("#1B2A40");
            if (!_updateResult.Success) return UiPalette.Brush("#3F2029");
            if (_updateResult.IsUpdateAvailable) return UiPalette.Brush("#3D321A");
            if (_updateResult.IsLocalNewer) return UiPalette.Brush("#16394A");
            return UiPalette.Brush("#173D32");
        }
    }

    public string UpdateStatusGlyph
    {
        get
        {
            if (_isInstallingUpdate) return "↓";
            if (_isCheckingUpdates) return "↻";
            if (_updateResult == null) return "i";
            if (!_updateResult.Success) return "!";
            if (_updateResult.IsUpdateAvailable) return "↑";
            if (_updateResult.IsLocalNewer) return "i";
            return "✓";
        }
    }

    public string UpdateLastCheckText
    {
        get
        {
            if (_isCheckingUpdates) return "проверяем сейчас…";
            return _updateLastCheckTime.HasValue
                ? _updateLastCheckTime.Value.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
                : "ещё не проверялось";
        }
    }

    public string UpdateCheckedAtText => _updateLastCheckTime.HasValue
        ? StrategyText.FormatWhen(_updateLastCheckTime.Value)
        : "ещё не проверялось";

    public string UpdateSourceText
    {
        get
        {
            if (_updateResult?.Success != true)
            {
                return string.Empty;
            }

            return "Источник: " + (_updateResult.Source ?? "GitHub") + "  ·  проверено " + _updateResult.CheckedAt.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        }
    }

    public string UpdateReleaseTitle
    {
        get
        {
            if (_updateResult?.Success != true) return string.Empty;
            var name = _updateResult.ReleaseName;
            if (string.IsNullOrWhiteSpace(name)) name = "zapret-discord-youtube " + LatestZapretVersion;
            return name!.Trim();
        }
    }

    public string UpdateReleaseDateText
    {
        get
        {
            if (_updateResult?.PublishedAt == null) return string.Empty;
            var local = _updateResult.PublishedAt.Value.ToLocalTime();
            var culture = CultureInfo.GetCultureInfo("ru-RU");
            return "Опубликован " + local.ToString("d MMMM yyyy, HH:mm", culture);
        }
    }

    public string UpdateReleaseNotes => SanitizeReleaseNotes(_updateResult?.ReleaseNotes, _updateResult?.Success == true);
    public bool HasReleaseNotes => !string.IsNullOrWhiteSpace(UpdateReleaseNotes);
    public string UpdateAssetsText
    {
        get
        {
            var assets = _updateResult?.Assets;
            return assets == null || assets.Count == 0 ? string.Empty : "Файлы релиза: " + string.Join("  ·  ", assets.Select(a => a.Name));
        }
    }
    public bool HasUpdateAssets => !string.IsNullOrWhiteSpace(UpdateAssetsText);
    public string UpdateReleaseUrl => _updateResult?.ReleaseUrl ?? (LatestZapretVersion != "—"
        ? UpdateService.RepositoryUrl + "/releases/tag/" + Uri.EscapeDataString(LatestZapretVersion)
        : UpdateService.RepositoryUrl + "/releases/latest");
    public string UpdateInstallHint
    {
        get
        {
            if (!IsUpdateAvailable)
            {
                return "Установлена актуальная версия. Приложение проверяет официальный релиз Flowseal и при необходимости предложит обновление.";
            }

            var asset = _updateResult == null ? null : UpdateInstaller.SelectWindowsArchive(_updateResult);
            if (asset == null || UpdateInstaller.GetSupportedDigest(asset) == null)
            {
                return "В ответе GitHub нет ZIP-архива с контрольной суммой SHA-256. Автоматическая установка недоступна — откройте официальную страницу релиза.";
            }

            return "Кнопка «Скачать и установить» загрузит официальный ZIP с github.com, проверит SHA-256, остановит подключение, удалит службы zapret/WinDivert и сохранит ваши списки *-user.txt, ipset-all.txt, отчёты и настройки.";
        }
    }

    private void InitializeUpdatesAndPings(string? previewLatestVersion, bool previewPings)
    {
        InstalledZapretVersion = ZapretInstalledVersion.Read(_paths.RootPath);
        _updateService = new UpdateService(InstalledZapretVersion);
        _previewPings = previewPings;
        _updateAutoTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromHours(6)
        };
        _updateAutoTimer.Tick += (_, _) =>
        {
            if (_autoUpdateEnabled && !_isCheckingUpdates)
            {
                _ = CheckForUpdatesAsync(true);
            }
        };
        _pingAutoTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _pingAutoTimer.Tick += (_, _) =>
        {
            if (_pingPageActive && !_isPinging && !_previewPings)
            {
                _ = RunPingCheckAsync(false);
            }
        };

        if (!string.IsNullOrWhiteSpace(previewLatestVersion) && ZapretVersion.IsValid(previewLatestVersion))
        {
            var latest = previewLatestVersion.Trim();
            ZapretVersion.TryCompare(latest, InstalledZapretVersion, out var comparison);
            _updateResult = new UpdateCheckResult
            {
                InstalledVersion = InstalledZapretVersion,
                LatestVersion = latest,
                Success = true,
                IsUpdateAvailable = comparison > 0,
                IsLocalNewer = comparison < 0,
                ReleaseName = latest,
                ReleaseUrl = UpdateService.RepositoryUrl + "/releases/tag/" + Uri.EscapeDataString(latest),
                Source = "предпросмотр",
                CheckedAt = DateTime.Now
            };
            _updateLastCheckTime = DateTime.Now;
        }

        if (_autoUpdateEnabled)
        {
            _updateAutoTimer.Start();
        }
    }

    public async Task CheckForUpdatesAsync(bool automatic = false, bool suppressNotification = false)
    {
        if (_isCheckingUpdates || _isInstallingUpdate || _extensionsShutdown || (automatic && !_autoUpdateEnabled))
        {
            return;
        }

        _isCheckingUpdates = true;
        RaiseUpdateUi();
        if (!automatic)
        {
            _logger.Info("Проверка обновлений zapret на GitHub…");
        }

        UpdateCheckResult? result = null;
        try
        {
            result = await _updateService.CheckAsync(_extensionsCts.Token);
        }
        catch (OperationCanceledException)
        {
            _isCheckingUpdates = false;
            RaiseUpdateUi();
            return;
        }
        catch (Exception ex)
        {
            result = UpdateCheckResult.Failed(InstalledZapretVersion, ex.Message);
        }

        if (_extensionsShutdown)
        {
            return;
        }

        _isCheckingUpdates = false;
        _updateResult = result;
        _updateLastCheckTime = DateTime.Now;

        if (result.Success && result.IsUpdateAvailable)
        {
            _logger.Ok($"Доступно обновление zapret {result.LatestVersion}: установлена {InstalledZapretVersion}, в репозитории {result.LatestVersion}.");
            if (!string.Equals(_notifiedUpdateVersion, result.LatestVersion, StringComparison.OrdinalIgnoreCase))
            {
                _notifiedUpdateVersion = result.LatestVersion;
                var alreadyNotified = string.Equals(_state.LastNotifiedUpdateVersion, result.LatestVersion, StringComparison.OrdinalIgnoreCase);
                var previewHost = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? string.Empty)
                    .EndsWith(".Preview", StringComparison.OrdinalIgnoreCase);
                if (!previewHost)
                {
                    _state.LastNotifiedUpdateVersion = result.LatestVersion;
                    SaveState();
                }

                if (!alreadyNotified && !suppressNotification)
                {
                    ShowToast($"Доступно обновление zapret {result.LatestVersion}. Подробности — во вкладке «Обновления».", false, false);
                }
            }
        }
        else if (result.Success)
        {
            _logger.Info(result.IsLocalNewer
                ? $"Установленная версия zapret {InstalledZapretVersion} новее опубликованной {result.LatestVersion}."
                : $"Установлена последняя версия zapret {InstalledZapretVersion}.");
            if (!automatic)
            {
                ShowToast(result.IsLocalNewer
                    ? $"Установленная версия {InstalledZapretVersion} новее релиза {result.LatestVersion}."
                    : $"Установлена последняя версия zapret {InstalledZapretVersion}.");
            }
        }
        else
        {
            _logger.Warn("Проверка обновлений не удалась: " + result.Error);
            if (!automatic)
            {
                ShowToast("Не удалось проверить обновления. " + result.Error, true);
            }
        }

        RaiseUpdateUi();
    }

    public async Task InstallUpdateAsync()
    {
        if (_isInstallingUpdate || _isBusy || _extensionsShutdown)
        {
            return;
        }

        if (!IsAdmin)
        {
            ShowToast("Для установки обновления нужны права администратора.", true);
            return;
        }

        if (_updateResult == null || !_updateResult.Success || !_updateResult.IsUpdateAvailable)
        {
            ShowToast("Обновление не требуется: установлена актуальная версия zapret.");
            return;
        }

        var previous = _connection.IsConnected ? _connection : _connections.RefreshFromSystem(false);
        if (previous.IsForeignService)
        {
            ShowToast("Обнаружена служба zapret из другой папки. Обновление отменено.", true);
            return;
        }

        _isBusy = true;
        _busyAction = "updating";
        _isInstallingUpdate = true;
        _updateInstallPercent = 0;
        _updateInstallStage = "Подготовка к загрузке…";
        _updateInstallCts = CancellationTokenSource.CreateLinkedTokenSource(_extensionsCts.Token);
        RaiseBusyProperties();
        RaiseUpdateUi();
        RaiseConnectionUi();

        var previousStopped = false;
        var shouldRestore = false;
        var installSucceeded = false;
        try
        {
            _logger.Info($"Запуск установки официального обновления zapret {_updateResult.LatestVersion}…");
            if (previous.IsConnected)
            {
                _updateInstallStage = "Приостанавливаем текущее подключение…";
                OnUpdateInstallProgress(new UpdateDownloadProgress { Stage = _updateInstallStage, Percent = 0 });
                _logger.Info("На время установки подключение приостанавливается.");
                await _connections.DisconnectAsync();
                previousStopped = true;
                shouldRestore = previous.Kind == ConnectionKind.Standalone;
            }

            _updateInstallStage = "Удаляем службы zapret и выгружаем драйвер WinDivert…";
            OnUpdateInstallProgress(new UpdateDownloadProgress { Stage = _updateInstallStage, Percent = 0 });
            var cleanup = await new WindowsServiceManager().RemoveZapretServicesAsync();
            _logger.Info("Подготовка к установке: " + cleanup.ToLogString());
            await Task.Delay(350, _updateInstallCts.Token);

            var installer = new UpdateInstaller();
            var progress = new Progress<UpdateDownloadProgress>(OnUpdateInstallProgress);
            var prepared = await installer.PrepareAsync(_updateResult, _paths.UpdatesDirectory, progress, _updateInstallCts.Token);
            _logger.Info($"Архив {prepared.AssetName} скачан и проверен (SHA-256 {prepared.Sha256}). Распакован во временную папку, начинаем установку.");
            var result = await Task.Run(
                () => installer.Install(prepared, _paths.RootPath, progress, _updateInstallCts.Token),
                _updateInstallCts.Token);
            installSucceeded = true;
            InstalledZapretVersion = ZapretInstalledVersion.Read(_paths.RootPath);
            var previousResult = _updateResult;
            _updateResult = new UpdateCheckResult
            {
                InstalledVersion = InstalledZapretVersion,
                LatestVersion = previousResult.LatestVersion,
                Success = true,
                IsUpdateAvailable = false,
                IsLocalNewer = false,
                ReleaseUrl = previousResult.ReleaseUrl,
                ReleaseName = previousResult.ReleaseName,
                PublishedAt = previousResult.PublishedAt,
                ReleaseNotes = previousResult.ReleaseNotes,
                Assets = previousResult.Assets,
                Source = previousResult.Source,
                CheckedAt = previousResult.CheckedAt
            };
            _updateService = new UpdateService(InstalledZapretVersion);
            _updateLastCheckTime = DateTime.Now;
            _logger.Ok($"zapret обновлён до {InstalledZapretVersion}. Установлено/обновлено файлов: {result.NewOrUpdatedFiles}; удалено устаревших: {result.RemovedOldFiles}; сохранено пользовательских файлов: {result.PreservedFiles.Count}; старых отчётов перенесено в архив: {result.ReportsArchived}. Резервная копия: {result.BackupDirectory}");
            foreach (var warning in result.Warnings)
            {
                _logger.Warn(warning);
            }

            ReloadData(_selectedItem?.FileName);
            OnPropertyChanged(nameof(GameFilterSummary));
            OnPropertyChanged(nameof(ActiveDisplayName));
            var restored = false;
            if (shouldRestore)
            {
                _updateInstallStage = "Восстанавливаем подключение…";
                OnUpdateInstallProgress(new UpdateDownloadProgress { Stage = _updateInstallStage, Percent = 100 });
                restored = await TryRestoreConnectionAsync(previous);
            }

            var message = $"zapret обновлён до {InstalledZapretVersion}.";
            if (restored)
            {
                message += " Подключение восстановлено.";
            }
            else if (previousStopped)
            {
                message += previous.Kind == ConnectionKind.Service
                    ? " Служба zapret удалена перед обновлением; при необходимости установите её заново."
                    : " Прежний способ не восстановлен — выберите доступный способ вручную.";
            }

            _logger.Ok(message + " Резервная копия: " + result.BackupDirectory);
            ShowToast(message);
        }
        catch (OperationCanceledException)
        {
            _logger.Warn("Установка обновления отменена. Незавершённые изменения отменены.");
            if (shouldRestore && !installSucceeded)
            {
                await TryRestoreConnectionAsync(previous);
            }

            ShowToast("Установка обновления отменена. Текущая версия сохранена.", false, false);
        }
        catch (Exception ex)
        {
            _logger.Error("Ошибка установки обновления: " + ex.Message);
            if (shouldRestore && !installSucceeded)
            {
                await TryRestoreConnectionAsync(previous);
            }

            ShowToast("Не удалось установить обновление: " + ex.Message, true);
        }
        finally
        {
            _isInstallingUpdate = false;
            _isBusy = false;
            _busyAction = null;
            _updateInstallCts?.Dispose();
            _updateInstallCts = null;
            RaiseBusyProperties();
            RaiseUpdateUi();
            RaiseConnectionUi();
            RaiseSummaryProperties();
            RaiseManagementProperties();
        }
    }

    public void CancelUpdateInstallation()
    {
        try
        {
            _updateInstallCts?.Cancel();
        }
        catch
        {
        }
    }

    /// <summary>Ручной аналог Remove Services из оригинального service.bat.</summary>
    public async Task RemoveServicesAsync()
    {
        if (_isBusy || _isInstallingUpdate)
        {
            ShowToast("Дождитесь завершения текущей операции.");
            return;
        }

        if (!IsAdmin)
        {
            ShowToast("Для удаления служб нужны права администратора.", true);
            return;
        }

        _isBusy = true;
        _busyAction = "removing-services";
        _lastError = null;
        RaiseBusyProperties();
        RaiseConnectionUi();
        try
        {
            _logger.Info("Удаление служб zapret/WinDivert по запросу пользователя…");
            try
            {
                _connections.Shutdown();
            }
            catch
            {
            }

            _connection = ConnectionSnapshot.None;
            var report = await new WindowsServiceManager().RemoveZapretServicesAsync();
            _logger.Info("Удаление служб: " + report.ToLogString());
            OnPropertyChanged(nameof(ServiceSummaryText));
            OnPropertyChanged(nameof(ServiceDescription));
            RaiseConnectionUi();
            if (report.Errors.Count == 0)
            {
                _logger.Ok("Службы zapret/WinDivert удалены, процессы winws/winws2 остановлены.");
                ShowToast("Службы zapret и WinDivert удалены, процессы winws остановлены.");
            }
            else
            {
                _logger.Warn("Удаление служб завершилось с замечаниями: " + string.Join(" | ", report.Errors));
                ShowToast("Удаление служб завершилось с замечаниями: " + string.Join("; ", report.Errors), true);
            }
        }
        catch (Exception ex)
        {
            _logger.Error("Не удалось удалить службы: " + ex.Message);
            ShowToast("Не удалось удалить службы: " + ex.Message, true);
        }
        finally
        {
            _isBusy = false;
            _busyAction = null;
            RaiseBusyProperties();
            RaiseConnectionUi();
            RaiseSummaryProperties();
            RaiseManagementProperties();
        }
    }

    private async Task<bool> TryRestoreConnectionAsync(ConnectionSnapshot previous)
    {
        if (!previous.IsConnected)
        {
            return false;
        }

        try
        {
            var lookup = _strategies.ToDictionary(s => s.FileName, StringComparer.OrdinalIgnoreCase);
            await _connections.RestoreAsync(previous, lookup, CancellationToken.None);
            _logger.Ok("Прежнее подключение восстановлено после установки обновления.");
            return _connections.Snapshot.IsConnected;
        }
        catch (Exception ex)
        {
            _logger.Warn("Не удалось восстановить подключение после установки: " + ex.Message);
            return false;
        }
    }

    private void OnUpdateInstallProgress(UpdateDownloadProgress progress)
    {
        if (!_isInstallingUpdate)
        {
            return;
        }

        _updateInstallStage = progress.Stage;
        _updateInstallPercent = progress.Percent;
        foreach (var name in new[]
                 {
                     nameof(UpdateInstallStageText), nameof(UpdateInstallPercent), nameof(UpdateInstallPercentText),
                     nameof(UpdateBannerText), nameof(UpdateSubtitle), nameof(UpdateHeadline), nameof(UpdateInstallButtonText)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    private void RaiseUpdateUi()
    {
        foreach (var name in new[]
                 {
                     nameof(IsCheckingUpdates), nameof(CanCheckUpdates), nameof(UpdateCheckButtonText),
                     nameof(IsUpdateAvailable), nameof(IsUpdateUpToDate), nameof(IsLocalVersionNewer),
                     nameof(HasUpdateError), nameof(HasUpdateResult), nameof(UpdateBannerVisible),
                     nameof(LatestZapretVersion), nameof(UpdateBannerTitle), nameof(UpdateBannerText),
                     nameof(UpdateHeadline), nameof(UpdateSubtitle), nameof(UpdateStatusBrush),
                     nameof(UpdateStatusBackground), nameof(UpdateStatusGlyph), nameof(UpdateLastCheckText),
                     nameof(UpdateCheckedAtText), nameof(UpdateSourceText), nameof(UpdateReleaseTitle),
                     nameof(UpdateReleaseDateText), nameof(UpdateReleaseNotes), nameof(HasReleaseNotes),
                     nameof(UpdateAssetsText), nameof(HasUpdateAssets), nameof(UpdateReleaseUrl), nameof(UpdateInstallHint),
                     nameof(IsInstallingUpdate), nameof(CanInstallUpdate), nameof(UpdateInstallButtonText),
                     nameof(UpdateInstallStageText), nameof(UpdateInstallPercent), nameof(UpdateInstallPercentText)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    private static string SanitizeReleaseNotes(string? raw, bool success)
    {
        if (!success)
        {
            return string.Empty;
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            return "Текст релиза не получен (использован резервный источник версии). Откройте страницу релиза на GitHub, чтобы посмотреть изменения.";
        }

        var text = raw.Replace("\r\n", "\n").Replace('\r', '\n');
        text = Regex.Replace(text, @"!\[[^\]]*\]\([^)]*\)", string.Empty);
        text = Regex.Replace(text, @"\[([^\]]+)\]\([^)]*\)", "$1");
        text = Regex.Replace(text, @"https?://\S+", string.Empty);
        text = Regex.Replace(text, @"[*_`>#]+", string.Empty);
        text = Regex.Replace(text, @"(?m)^\s*[-–—]\s*", "• ");
        text = Regex.Replace(text, @"(?m)^\s*---\s*$", string.Empty);
        text = Regex.Replace(text, @"\n{3,}", "\n\n");
        text = text.Trim();
        return text.Length <= 1500 ? text : text[..1497].TrimEnd() + "…";
    }

    // ----- Пинги по ресурсам -----

    public int PingTotalCount => _pingTargets.Count;
    public int PingRespondedCount => _pingTargets.Values.Count(t => t.IsReachable);
    public bool IsPinging => _isPinging;
    public bool CanPing => !_isPinging;
    public string PingButtonText => _isPinging ? "Проверяем…" : "Проверить пинги";
    public string PingRespondedText => $"{PingRespondedCount} из {PingTotalCount}";
    public string PingAverageText
    {
        get
        {
            var values = _pingTargets.Values.Where(t => t.AverageMs.HasValue).Select(t => (double)t.AverageMs!.Value).ToList();
            return values.Count == 0 ? "—" : $"{Math.Round(values.Average())} мс";
        }
    }

    public string PingMinText
    {
        get
        {
            var values = _pingTargets.Values.Where(t => t.MinMs.HasValue).Select(t => t.MinMs!.Value).ToList();
            return values.Count == 0 ? "—" : $"{values.Min()} мс";
        }
    }

    public string PingLastCheckText
    {
        get
        {
            if (_isPinging) return "обновляется…";
            return _lastPingCheck.HasValue ? _lastPingCheck.Value.ToString("HH:mm:ss", CultureInfo.InvariantCulture) : "ещё не было";
        }
    }

    public string PingStatusLine
    {
        get
        {
            if (_isPinging)
            {
                return "Измеряем ICMP-задержку до ресурсов…";
            }

            if (_lastPingCheck.HasValue)
            {
                return $"Последняя проверка: {_lastPingCheck.Value:HH:mm:ss}  ·  на этой вкладке пинги обновляются автоматически каждые 30 секунд.";
            }

            return "Нажмите «Проверить пинги» или просто оставайтесь на вкладке — проверка запустится автоматически.";
        }
    }

    private void BuildPingGroups()
    {
        var newKeys = _targets.Select(t => t.Key).ToList();
        var currentKeys = _pingTargets.Keys.ToList();
        if (newKeys.Count == currentKeys.Count && newKeys.All(k => _pingTargets.ContainsKey(k)))
        {
            return;
        }

        _pingAutoTimer?.Stop();
        PingGroups.Clear();
        _pingTargets.Clear();
        _pingGroupsByTarget.Clear();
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
            var groupVm = new PingGroupVm(group.Key, colors.Item1, colors.Item2);
            foreach (var target in group)
            {
                var targetVm = new PingTargetVm(target);
                groupVm.Targets.Add(targetVm);
                _pingTargets[target.Key] = targetVm;
                _pingGroupsByTarget[target.Key] = groupVm;
            }

            PingGroups.Add(groupVm);
        }

        OnPropertyChanged(nameof(PingGroups));
        if (_previewPings)
        {
            ApplyPreviewPings();
        }

        RaisePingUi();
    }

    public void SetPingPageActive(bool active)
    {
        _pingPageActive = active;
        if (active)
        {
            if (_previewPings)
            {
                RaisePingUi();
                return;
            }

            _pingAutoTimer?.Start();
            if (!_isPinging && (_lastPingCheck == null || DateTime.Now - _lastPingCheck.Value > TimeSpan.FromSeconds(5)))
            {
                _ = RunPingCheckAsync(false);
            }
        }
        else
        {
            _pingAutoTimer?.Stop();
        }
    }

    public async Task RunPingCheckAsync(bool manual = true)
    {
        if (_isPinging || _extensionsShutdown || _previewPings)
        {
            return;
        }

        if (_targets.Count == 0)
        {
            if (manual)
            {
                ShowToast("В utils\\targets.txt нет ресурсов для проверки пингами.", true);
            }

            return;
        }

        _isPinging = true;
        _pingCts = new CancellationTokenSource();
        foreach (var group in PingGroups)
        {
            foreach (var target in group.Targets)
            {
                target.SetChecking();
            }

            group.NotifyChanged();
        }

        RaisePingUi();
        try
        {
            var service = new ResourcePingService();
            var progress = new Progress<PingProgress>(p => OnPingProgress(p.Result));
            var results = await service.CheckAsync(_targets, progress: progress, cancellationToken: _pingCts.Token);
            foreach (var result in results)
            {
                ApplyPingResult(result);
            }

            _lastPingCheck = DateTime.Now;
            if (manual)
            {
                _logger.Info($"Пинги ресурсов: отвечают {PingRespondedCount} из {PingTotalCount}, средний {PingAverageText}, минимальный {PingMinText}.");
            }
        }
        catch (OperationCanceledException)
        {
            foreach (var target in _pingTargets.Values.Where(t => t.IsChecking))
            {
                target.ResetIdle();
                if (_pingGroupsByTarget.TryGetValue(target.Key, out var group))
                {
                    group.NotifyChanged();
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Error("Не удалось выполнить проверку пингов: " + ex.Message);
            if (manual)
            {
                ShowToast("Не удалось проверить пинги: " + ex.Message, true);
            }
        }
        finally
        {
            _isPinging = false;
            _pingCts?.Dispose();
            _pingCts = null;
            RaisePingUi();
        }
    }

    private void OnPingProgress(ResourcePingResult result)
    {
        if (_extensionsShutdown)
        {
            return;
        }

        ApplyPingResult(result);
    }

    private void ApplyPingResult(ResourcePingResult result)
    {
        if (!_pingTargets.TryGetValue(result.TargetKey, out var target))
        {
            return;
        }

        target.ApplyResult(result);
        if (_pingGroupsByTarget.TryGetValue(result.TargetKey, out var group))
        {
            group.NotifyChanged();
        }

        RaisePingSummary();
    }

    private void ApplyPreviewPings()
    {
        var samples = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["DiscordMain"] = new[] { 34, 38 }, ["DiscordGateway"] = new[] { 42, 46 }, ["DiscordCDN"] = new[] { 37, 40 }, ["DiscordUpdates"] = new[] { 45, 49 },
            ["YouTubeWeb"] = new[] { 54, 62 }, ["YouTubeShort"] = new[] { 61, 67 }, ["YouTubeImage"] = new[] { 47, 52 }, ["YouTubeVideoRedirect"] = new[] { 58, 64 },
            ["GoogleMain"] = new[] { 31, 35 }, ["GoogleGstatic"] = new[] { 38, 44 }, ["GoogleDNS8888"] = new[] { 27, 29 }, ["GoogleDNS8844"] = new[] { 29, 32 },
            ["CloudflareWeb"] = new[] { 66, 74 }, ["CloudflareCDN"] = new[] { 132, 148 }, ["CloudflareDNS1111"] = new[] { 36, 39 }, ["CloudflareDNS1001"] = new[] { 39, 42 }
        };
        foreach (var target in _pingTargets.Values)
        {
            if (!samples.TryGetValue(target.Key, out var values))
            {
                continue;
            }

            target.ApplyResult(new ResourcePingResult
            {
                TargetKey = target.Key,
                Group = target.Group,
                Host = target.Host,
                DisplayName = target.DisplayName,
                AverageMs = (int)Math.Round(values.Average()),
                MinMs = values.Min(),
                ProbesSucceeded = values.Length,
                ProbesAttempted = values.Length
            });
        }

        foreach (var group in PingGroups)
        {
            group.NotifyChanged();
        }

        _lastPingCheck = DateTime.Now;
    }

    private void RaisePingSummary()
    {
        foreach (var name in new[]
                 {
                     nameof(PingRespondedCount), nameof(PingRespondedText), nameof(PingAverageText), nameof(PingMinText),
                     nameof(PingLastCheckText), nameof(PingStatusLine)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    private void RaisePingUi()
    {
        foreach (var name in new[]
                 {
                     nameof(IsPinging), nameof(CanPing), nameof(PingButtonText), nameof(PingTotalCount),
                     nameof(PingRespondedCount), nameof(PingRespondedText), nameof(PingAverageText), nameof(PingMinText),
                     nameof(PingLastCheckText), nameof(PingStatusLine)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    private void ShutdownExtensions()
    {
        if (_extensionsShutdown)
        {
            return;
        }

        _extensionsShutdown = true;
        _updateAutoTimer?.Stop();
        _pingAutoTimer?.Stop();
        try
        {
            _extensionsCts.Cancel();
            _pingCts?.Cancel();
            _updateInstallCts?.Cancel();
        }
        catch
        {
        }
    }
}
