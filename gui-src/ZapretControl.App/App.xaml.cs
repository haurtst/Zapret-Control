using System.Windows;
using ZapretControl.App.Services;

namespace ZapretControl.App;

public partial class App : Application
{
    private const string MutexName = @"Local\ZapretControl.SingleInstance";
    private const string ShowEventName = @"Local\ZapretControl.ShowWindow";
    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;
    private CancellationTokenSource? _showListenerCts;
    private MainWindow? _window;
    private AppLogger? _logger;
    public bool IsSessionEnding { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var options = AppOptions.Parse(e.Args);
        if (options.ShowExistingOnly)
        {
            TrySignalExistingInstance();
            Shutdown();
            return;
        }

        var actualAdmin = ElevationHelper.IsAdministrator();
        var processPath = Environment.ProcessPath ?? string.Empty;
        var executableName = Path.GetFileNameWithoutExtension(processPath);
        var isDotnetHost = executableName.Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        var isPreviewHost = executableName.EndsWith(".Preview", StringComparison.OrdinalIgnoreCase);

        if (!options.NoElevate && !options.PreviewAdmin && !actualAdmin && !isDotnetHost && !isPreviewHost)
        {
            if (ElevationHelper.TryStartElevated(processPath, Path.GetDirectoryName(processPath) ?? AppContext.BaseDirectory, out _))
            {
                Shutdown();
                return;
            }

            // Пользователь отменил UAC — продолжаем в ограниченном режиме с понятной плашкой.
        }

        var isScreenshot = !string.IsNullOrWhiteSpace(options.ScreenshotPath);
        if (!isScreenshot && !isPreviewHost && !AcquireInstance(options.ReplaceInstance))
        {
            if (!TrySignalExistingInstance())
            {
                MessageBox.Show(
                    "Zapret Control уже запущен, но его окно не отвечает на запрос открытия. Возможно, работает прежняя версия приложения: завершите её через значок в трее и запустите снова.",
                    "Zapret Control",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }

            Shutdown();
            return;
        }

        try
        {
            var paths = AppPaths.Discover();
            _logger = new AppLogger(paths.LogFile);
            _logger.StartupHeader($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} · Zapret Control 1.3");
            _logger.Info($"Папка zapret: {paths.RootPath}");
            var isAdmin = actualAdmin || options.PreviewAdmin;
            _logger.Info(isAdmin
                ? "Приложение запущено с правами администратора."
                : "Ограниченный режим: подключение и проверка недоступны до перезапуска от администратора.");
            var state = AppStateStore.Load(paths.StateFile);
            _window = new MainWindow(paths, _logger, state, isAdmin, options);
            var window = _window;
            var closed = new TaskCompletionSource<bool>();
            window.Closed += (_, _) =>
            {
                closed.TrySetResult(true);
                Shutdown();
            };
            MainWindow = window;
            if (!isScreenshot)
            {
                StartShowListener();
            }

            window.Show();

            if (isScreenshot)
            {
                await window.CapturePagesAsync(options.ScreenshotPath!, options.ScreenshotPage, options.Width, options.Height);
                window.Close();
                await closed.Task;
            }
        }
        catch (Exception ex)
        {
            try
            {
                _logger?.Error("Фатальная ошибка запуска: " + ex);
            }
            catch
            {
            }

            MessageBox.Show(
                "Не удалось запустить Zapret Control.\n\n" + ex.Message,
                "Zapret Control",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    public void ReleaseSingleInstance()
    {
        try
        {
            _instanceMutex?.ReleaseMutex();
        }
        catch
        {
        }

        _instanceMutex?.Dispose();
        _instanceMutex = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _window?.ForceShutdown();
        try
        {
            _showListenerCts?.Cancel();
        }
        catch
        {
        }

        _showEvent?.Dispose();
        _showEvent = null;
        _showListenerCts?.Dispose();
        _showListenerCts = null;
        ReleaseSingleInstance();
        base.OnExit(e);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        IsSessionEnding = true;
        base.OnSessionEnding(e);
    }

    private void StartShowListener()
    {
        try
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            _showListenerCts = new CancellationTokenSource();
            var token = _showListenerCts.Token;
            var showEvent = _showEvent;
            Task.Run(() =>
            {
                try
                {
                    var handles = new WaitHandle[] { showEvent, token.WaitHandle };
                    while (!token.IsCancellationRequested)
                    {
                        var signaled = WaitHandle.WaitAny(handles);
                        if (token.IsCancellationRequested)
                        {
                            break;
                        }

                        if (signaled == 0)
                        {
                            Dispatcher.BeginInvoke(new Action(() => _window?.RestoreFromTray()));
                        }
                    }
                }
                catch (ObjectDisposedException)
                {
                }
                catch (OperationCanceledException)
                {
                }
                catch
                {
                }
            });
        }
        catch
        {
        }
    }

    private static bool TrySignalExistingInstance()
    {
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (true)
        {
            try
            {
                using var showEvent = EventWaitHandle.OpenExisting(ShowEventName);
                showEvent.Set();
                return true;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            Thread.Sleep(150);
        }
    }

    private bool AcquireInstance(bool replace)
    {
        var deadline = replace ? DateTime.UtcNow.AddSeconds(7) : DateTime.UtcNow;
        while (true)
        {
            var mutex = new Mutex(false, MutexName);
            var owned = false;
            try
            {
                owned = mutex.WaitOne(0, false);
            }
            catch (AbandonedMutexException)
            {
                owned = true;
            }

            if (owned)
            {
                _instanceMutex = mutex;
                return true;
            }

            mutex.Dispose();
            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            Thread.Sleep(180);
        }
    }
}
