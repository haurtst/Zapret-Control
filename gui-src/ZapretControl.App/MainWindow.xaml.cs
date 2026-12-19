using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ZapretControl.App.Services;
using ZapretControl.App.ViewModels;
using ZapretControl.Core;

namespace ZapretControl.App;

public partial class MainWindow : Window
{
    private readonly AppPaths _paths;
    private readonly AppLogger _logger;
    private readonly AppState _state;
    private readonly AppOptions _options;
    private readonly ConnectionManager _connections;
    private readonly MainViewModel _vm;
    private readonly bool _isScreenshot;
    private Task? _currentOperation;
    private bool _navReady;
    private bool _closingApproved;
    private bool _closingInProgress;
    private bool _cleanedUp;
    private bool _exitRequested;
    private bool _isInTray;
    private bool _trayHintShown;
    private string _currentPage = "home";
    private TrayIconManager? _tray;

    public MainWindow(AppPaths paths, AppLogger logger, AppState state, bool isAdmin, AppOptions options)
    {
        InitializeComponent();
        _paths = paths;
        _logger = logger;
        _state = state;
        _options = options;
        _isScreenshot = !string.IsNullOrWhiteSpace(options.ScreenshotPath);
        _connections = new ConnectionManager(paths, logger);
        _vm = new MainViewModel(
            paths,
            logger,
            _connections,
            state,
            isAdmin,
            options.PreviewDisconnected,
            options.PreviewUpdateVersion,
            options.PreviewPings);
        DataContext = _vm;
        _vm.PropertyChanged += Vm_PropertyChanged;
        _vm.ExitRequested += () => Dispatcher.BeginInvoke(new Action(RequestExit));
        _vm.OpenTestPageRequested += () => Dispatcher.BeginInvoke(new Action(async () =>
        {
            if (_vm.IsBusy || _vm.IsTesting) return;
            SelectPage("test");
            await RunOperationAsync(_vm.StartAllTestsAsync());
        }));

        if (!_isScreenshot)
        {
            try
            {
                _tray = new TrayIconManager();
                _tray.OpenRequested += () => Dispatcher.BeginInvoke(new Action(RestoreFromTray));
                _tray.CheckUpdatesRequested += () => Dispatcher.BeginInvoke(new Action(TrayCheckUpdates));
                _tray.ExitRequested += () => Dispatcher.BeginInvoke(new Action(RequestExit));
                UpdateTrayState();
            }
            catch (Exception ex)
            {
                _logger.Warn("Не удалось создать значок в трее: " + ex.Message);
                _tray = null;
            }
        }

        if (_isScreenshot)
        {
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -32000;
            Top = 0;
            Width = options.Width;
            Height = options.Height;
        }
        else
        {
            var workArea = SystemParameters.WorkArea;
            var width = state.WindowWidth ?? 1400;
            var height = state.WindowHeight ?? 900;
            Width = Math.Max(MinWidth, Math.Min(width, workArea.Width - 24));
            Height = Math.Max(MinHeight, Math.Min(height, workArea.Height - 24));
        }

        Loaded += (_, _) =>
        {
            _navReady = true;
            UpdateMaximizeGlyph();
            UpdateTrayState();
            if (!_isScreenshot)
            {
                if (_vm.AutoUpdateEnabled)
                {
                    _ = _vm.CheckForUpdatesAsync(true);
                }
            }
        };
        StateChanged += (_, _) => UpdateMaximizeGlyph();
    }

    public async Task CapturePagesAsync(string path, string page, double width, double height)
    {
        if (string.Equals(_options.PreviewUpdateVersion, "live", StringComparison.OrdinalIgnoreCase))
        {
            await _vm.CheckForUpdatesAsync(false, suppressNotification: true);
        }

        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(350);
        if (_navReady)
        {
            SelectPage(page);
        }
        else
        {
            ShowPage(page);
        }
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(300);
        UpdateLayout();
        var root = Content as FrameworkElement ?? this;
        var pixelWidth = (int)Math.Ceiling(root.ActualWidth);
        var pixelHeight = (int)Math.Ceiling(root.ActualHeight);
        if (pixelWidth <= 0 || pixelHeight <= 0)
        {
            return;
        }

        var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var stream = File.Create(path))
        {
            encoder.Save(stream);
        }

        _logger.Info($"Снимок интерфейса сохранён: {path} ({pixelWidth}×{pixelHeight}, страница {page}).");
    }

    public void ForceShutdown()
    {
        Cleanup();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_closingApproved)
        {
            base.OnClosing(e);
            return;
        }

        var sessionEnding = Application.Current is App { IsSessionEnding: true };
        if (!_exitRequested && !_isScreenshot && !sessionEnding && _tray != null)
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(new Action(HideToTray), DispatcherPriority.Normal);
            return;
        }

        _exitRequested = true;
        e.Cancel = true;
        if (_closingInProgress)
        {
            return;
        }

        _closingInProgress = true;
        Dispatcher.BeginInvoke(new Action(FinishClosingAsync), DispatcherPriority.Normal);
    }

    private async void FinishClosingAsync()
    {
        try
        {
            _vm.CancelUpdateInstallation();
            _vm.CancelTests();
            var operation = _currentOperation;
            if (operation != null)
            {
                try
                {
                    await operation;
                }
                catch
                {
                }
            }

            Cleanup();
        }
        finally
        {
            _closingApproved = true;
            Close();
        }
    }

    private void Cleanup()
    {
        if (_cleanedUp)
        {
            return;
        }

        _cleanedUp = true;
        try
        {
            if (!_isScreenshot)
            {
                _vm.SaveWindowSize(ActualWidth, ActualHeight);
            }
        }
        catch
        {
        }

        _vm.ShutdownImmediately();
        _tray?.Dispose();
        _tray = null;
    }

    private void UpdateMaximizeGlyph()
    {
        if (MaximizeGlyph == null)
        {
            return;
        }

        MaximizeGlyph.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch
            {
            }
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_tray != null)
        {
            HideToTray();
        }
        else
        {
            RequestExit();
        }
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!_navReady || _vm == null)
        {
            return;
        }

        if (sender is RadioButton button && button.Tag is string tag)
        {
            ShowPage(tag);
        }
    }

    private void SelectPage(string tag)
    {
        var target = tag switch
        {
            "test" => NavTest,
            "pings" => NavPings,
            "updates" => NavUpdates,
            "service" => NavService,
            "log" => NavLog,
            "about" => NavAbout,
            _ => NavHome
        };
        _navReady = false;
        target.IsChecked = true;
        _navReady = true;
        ShowPage(tag);
    }

    private void ShowPage(string tag)
    {
        if (HomePage == null)
        {
            return;
        }

        HomePage.Visibility = tag == "home" ? Visibility.Visible : Visibility.Collapsed;
        TestPage.Visibility = tag == "test" ? Visibility.Visible : Visibility.Collapsed;
        PingsPage.Visibility = tag == "pings" ? Visibility.Visible : Visibility.Collapsed;
        UpdatesPage.Visibility = tag == "updates" ? Visibility.Visible : Visibility.Collapsed;
        ServicePage.Visibility = tag == "service" ? Visibility.Visible : Visibility.Collapsed;
        LogPage.Visibility = tag == "log" ? Visibility.Visible : Visibility.Collapsed;
        AboutPage.Visibility = tag == "about" ? Visibility.Visible : Visibility.Collapsed;
        _currentPage = tag;
        if (_vm != null)
        {
            _vm.SetPingPageActive(tag == "pings" && !_isInTray);
        }

        if (tag == "log")
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (LogTextBox != null)
                {
                    LogTextBox.ScrollToEnd();
                }
            }), DispatcherPriority.Background);
        }
    }

    private void GoHome_Click(object sender, RoutedEventArgs e) => SelectPage("home");

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (!_navReady || _vm == null)
        {
            return;
        }

        if (sender is RadioButton button
            && button.Tag is string tag
            && Enum.TryParse<StrategyFilter>(tag, true, out var filter))
        {
            _vm.SetFilter(filter);
        }
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy)
        {
            return;
        }

        await RunOperationAsync(_vm.ConnectButtonAsync());
    }

    private async void StrategyList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.IsBusy || _vm.SelectedItem == null)
        {
            return;
        }

        var source = e.OriginalSource as DependencyObject;
        var item = FindAncestor<ListBoxItem>(source);
        if (item == null)
        {
            return;
        }

        e.Handled = true;
        await RunOperationAsync(_vm.ConnectButtonAsync());
    }

    private async void RunAllTests_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy)
        {
            return;
        }

        SelectPage("test");
        await RunOperationAsync(_vm.StartAllTestsAsync());
    }

    private async void RunSelectedTest_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy)
        {
            return;
        }

        await RunOperationAsync(_vm.StartSelectedTestAsync());
    }

    private void CancelTests_Click(object sender, RoutedEventArgs e) => _vm.CancelTests();

    private async void PingRefresh_Click(object sender, RoutedEventArgs e)
    {
        await _vm.RunPingCheckAsync(true);
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        await _vm.CheckForUpdatesAsync(false);
    }

    private async void RemoveServices_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy)
        {
            return;
        }

        await RunOperationAsync(_vm.RemoveServicesAsync());
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy)
        {
            return;
        }

        SelectPage("updates");
        await RunOperationAsync(_vm.InstallUpdateAsync());
    }

    private void OpenUpdateRelease_Click(object sender, RoutedEventArgs e)
    {
        OpenUrl(_vm.UpdateReleaseUrl, "страницу релиза");
    }

    private void GoUpdates_Click(object sender, RoutedEventArgs e) => SelectPage("updates");

    private void OpenProject_Click(object sender, RoutedEventArgs e) => OpenUrl(MainViewModel.ProjectUrl, "GitHub проекта");

    private async Task RunOperationAsync(Task operation)
    {
        _currentOperation = operation;
        try
        {
            await operation;
        }
        catch (Exception ex)
        {
            _logger.Error("Необработанная ошибка операции: " + ex);
            _vm.ShowToast("Непредвиденная ошибка: " + ex.Message, true);
        }
        finally
        {
            if (ReferenceEquals(_currentOperation, operation))
            {
                _currentOperation = null;
            }
        }
    }

    private void Elevate_Click(object sender, RoutedEventArgs e)
    {
        var processPath = Environment.ProcessPath ?? string.Empty;
        if (!ElevationHelper.TryStartElevated(processPath, _paths.RootPath, out var error, "--replace"))
        {
            _vm.ShowToast(error ?? "Не удалось перезапустить приложение с правами администратора.", true);
            return;
        }

        if (Application.Current is App app)
        {
            app.ReleaseSingleInstance();
        }

        Cleanup();
        _closingApproved = true;
        Close();
    }

    private void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_vm.LogText ?? string.Empty);
            _vm.ShowToast("Журнал скопирован в буфер обмена.");
        }
        catch (Exception ex)
        {
            _vm.ShowToast("Не удалось скопировать журнал: " + ex.Message, true);
        }
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e) => OpenFileOrFolder(_paths.LogFile, "Файл журнала");

    private void OpenResults_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_paths.ResultsDirectory);
        }
        catch
        {
        }

        OpenFileOrFolder(_paths.ResultsDirectory, "Папка отчётов");
    }

    private void OpenRoot_Click(object sender, RoutedEventArgs e) => OpenFileOrFolder(_paths.RootPath, "Папка программы");

    private void OpenTargets_Click(object sender, RoutedEventArgs e) => OpenFileOrFolder(_paths.TargetsFile, "Файл targets.txt");

    private void OpenReport_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.Tag is string path)
        {
            OpenFileOrFolder(path, "Файл отчёта");
        }
    }

    private void OpenUrl(string url, string label)
    {
        try
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps
                || (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                    && !uri.Host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase)))
            {
                _vm.ShowToast("Ссылка на " + label + " имеет недопустимый адрес.", true);
                return;
            }

            Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _vm.ShowToast("Не удалось открыть " + label + ": " + ex.Message, true);
        }
    }

    public void RestoreFromTray()
    {
        if (_isScreenshot || _cleanedUp || _closingApproved)
        {
            return;
        }

        _isInTray = false;
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        ShowInTaskbar = true;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
        if (_currentPage == "pings")
        {
            _vm.SetPingPageActive(true);
        }

        UpdateTrayState();
    }

    public void RequestExit()
    {
        if (_cleanedUp)
        {
            return;
        }

        _exitRequested = true;
        _logger.Info("Запрошен полный выход из Zapret Control.");
        Close();
    }

    private void HideToTray()
    {
        if (_isScreenshot || _isInTray || _closedOrExiting())
        {
            return;
        }

        if (_tray == null)
        {
            WindowState = WindowState.Minimized;
            return;
        }

        _vm.SetPingPageActive(false);
        _isInTray = true;
        Hide();
        UpdateTrayState();
        _logger.Info("Окно свёрнуто в трей; приложение и подключение продолжают работать.");
        if (!_trayHintShown)
        {
            _trayHintShown = true;
            _tray.ShowBalloon("Zapret Control", "Приложение свёрнуто в трей и продолжает работать. Нажмите на значок, чтобы открыть окно.");
        }
    }

    private bool _closedOrExiting() => _exitRequested || _cleanedUp || _closingApproved;

    private void TrayCheckUpdates()
    {
        RestoreFromTray();
        SelectPage("updates");
        _ = _vm.CheckForUpdatesAsync(false);
    }

    private void UpdateTrayState()
    {
        if (_tray == null)
        {
            return;
        }

        var connected = _vm.IsConnected;
        var status = connected ? $"{_vm.ActiveDisplayName} · Подключено" : "Не подключено";
        var tooltip = "Zapret Control · " + (connected ? _vm.ActiveDisplayName + " · подключено" : "не подключено");
        if (_vm.UpdateBannerVisible)
        {
            tooltip += $" · обновление {_vm.LatestZapretVersion}";
        }

        _tray.UpdateState(status, tooltip);
    }

    private void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsConnected)
            or nameof(MainViewModel.ActiveDisplayName)
            or nameof(MainViewModel.UpdateBannerVisible)
            or nameof(MainViewModel.LatestZapretVersion)
            or nameof(MainViewModel.GlobalStatusText))
        {
            UpdateTrayState();
        }

        if (e.PropertyName == nameof(MainViewModel.ToastVisible) && _vm.ToastVisible && _isInTray == false && _tray != null && !IsVisible)
        {
            // Окно может быть скрыто без флага, если его скрыла сама Windows; всё равно показываем уведомление в трее.
            _tray.ShowBalloon(_vm.ToastTitle, _vm.ToastText, _vm.ToastTitle == "Ошибка");
        }
        else if (e.PropertyName == nameof(MainViewModel.ToastVisible) && _vm.ToastVisible && _isInTray && _tray != null)
        {
            _tray.ShowBalloon(_vm.ToastTitle, _vm.ToastText, _vm.ToastTitle == "Ошибка");
        }
    }

    private void OpenFileOrFolder(string path, string label)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                _vm.ShowToast(label + " не найден: " + path, true);
                return;
            }

            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _vm.ShowToast("Не удалось открыть «" + label + "»: " + ex.Message, true);
        }
    }

    private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source != null)
        {
            if (source is T match)
            {
                return match;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }
}
