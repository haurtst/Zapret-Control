using System.Diagnostics;
using ZapretControl.Core;

namespace ZapretControl.App.Services;

public enum ConnectionKind
{
    None,
    Standalone,
    Service
}

public sealed record ConnectionSnapshot(
    ConnectionKind Kind,
    string? StrategyFileName,
    int ProcessId,
    bool IsForeignService)
{
    public static readonly ConnectionSnapshot None = new(ConnectionKind.None, null, 0, false);
    public bool IsConnected => Kind != ConnectionKind.None;
}

public sealed class ConnectionChangedEventArgs : EventArgs
{
    public required ConnectionSnapshot Snapshot { get; init; }
    public string? Message { get; init; }
    public bool UnexpectedExit { get; init; }
}

/// <summary>
/// Управляет прямым запуском winws.exe. Если установлена служба zapret из этой же папки,
/// она временно останавливается на время сеанса и не удаляется.
/// </summary>
public sealed class ConnectionManager : IDisposable
{
    private readonly AppPaths _paths;
    private readonly AppLogger _logger;
    private readonly WindowsServiceManager _services;
    private readonly Action<Process>? _configureChild;
    private readonly object _gate = new();
    private WinwsProcess? _process;
    private ConnectionSnapshot _snapshot = ConnectionSnapshot.None;
    private bool _disposed;

    public ConnectionManager(AppPaths paths, AppLogger logger, Action<Process>? configureChild = null)
    {
        _paths = paths;
        _logger = logger;
        _services = new WindowsServiceManager();
        _configureChild = configureChild;
    }

    public event Action<ConnectionChangedEventArgs>? StateChanged;

    public ConnectionSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return _snapshot;
            }
        }
    }

    public WindowsServiceInfo QueryService() => _services.Query(_paths.RootPath);

    /// <summary>Синхронизирует состояние со службой zapret при запуске приложения.</summary>
    public ConnectionSnapshot RefreshFromSystem(bool raiseEvent = false)
    {
        ConnectionSnapshot next;
        lock (_gate)
        {
            if (_process != null && !_process.HasExited)
            {
                return _snapshot;
            }

            var info = _services.Query(_paths.RootPath);
            if (info.Exists && IsActiveState(info.State))
            {
                next = new ConnectionSnapshot(
                    ConnectionKind.Service,
                    info.IsOwnedByCurrentRepository ? info.InstalledStrategyFileName : null,
                    0,
                    !info.IsOwnedByCurrentRepository);
            }
            else
            {
                next = ConnectionSnapshot.None;
            }

            _snapshot = next;
        }

        if (raiseEvent)
        {
            Raise(next, null, false);
        }

        return next;
    }

    public async Task<ConnectionSnapshot> ConnectAsync(Strategy strategy, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        _logger.Info($"Подключение способа «{strategy.DisplayName}» ({strategy.FileName})…");
        await StopCurrentForExclusiveUseAsync().ConfigureAwait(false);
        SetNoneAndRaise(null);
        await KillStrayWinwsAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        WinwsProcess? process = null;
        try
        {
            process = WinwsProcess.Start(strategy, _configureChild, _logger.Process);
            process.Exited += OnManagedProcessExited;
            await process.WaitUntilReadyAsync(cancellationToken).ConfigureAwait(false);
            if (process.HasExited)
            {
                throw new ZapretStartException($"winws.exe завершился при запуске (код {process.ExitCode}).", process.ErrorTail);
            }

            var snapshot = new ConnectionSnapshot(ConnectionKind.Standalone, strategy.FileName, process.Id, false);
            lock (_gate)
            {
                ThrowIfDisposed();
                _process = process;
                _snapshot = snapshot;
            }

            _logger.Ok($"Обход включён: {strategy.DisplayName}, PID {process.Id}. Служба zapret не используется.");
            Raise(snapshot, null, false);
            return snapshot;
        }
        catch (OperationCanceledException)
        {
            await CleanupFailedProcessAsync(process).ConfigureAwait(false);
            SetNoneAndRaise(null);
            throw;
        }
        catch (Exception ex)
        {
            await CleanupFailedProcessAsync(process).ConfigureAwait(false);
            SetNoneAndRaise(null);
            var message = BuildStartError(ex, process);
            _logger.Error("Не удалось подключиться: " + message);
            throw new InvalidOperationException(message, ex);
        }
    }

    public async Task DisconnectAsync()
    {
        ThrowIfDisposed();
        var current = Snapshot;
        if (current.Kind == ConnectionKind.None)
        {
            return;
        }

        if (current.Kind == ConnectionKind.Service)
        {
            var info = _services.Query(_paths.RootPath);
            if (!info.Exists)
            {
                SetNoneAndRaise(null);
                return;
            }

            if (!info.IsOwnedByCurrentRepository)
            {
                throw new InvalidOperationException(
                    "Служба zapret установлена из другой папки. Приложение не будет останавливать чужую службу.");
            }

            _logger.Info("Останавливаю службу Windows zapret…");
            await _services.StopAndWaitAsync().ConfigureAwait(false);
            _logger.Ok("Служба zapret остановлена. Она осталась установленной и не удалена.");
            SetNoneAndRaise(null);
            return;
        }

        var strategyName = current.StrategyFileName;
        await DetachAndStopProcessAsync().ConfigureAwait(false);
        _logger.Ok($"Обход отключён{(strategyName == null ? string.Empty : ": " + strategyName)}.");
        SetNoneAndRaise(null);
    }

    /// <summary>Восстанавливает соединение, которое было активно до запуска проверки.</summary>
    public async Task RestoreAsync(
        ConnectionSnapshot previous,
        IReadOnlyDictionary<string, Strategy> strategies,
        CancellationToken cancellationToken = default)
    {
        switch (previous.Kind)
        {
            case ConnectionKind.None:
                return;
            case ConnectionKind.Service:
            {
                var info = _services.Query(_paths.RootPath);
                if (!info.Exists)
                {
                    throw new InvalidOperationException("Служба zapret была удалена во время проверки и не может быть запущена автоматически.");
                }

                if (!info.IsOwnedByCurrentRepository)
                {
                    throw new InvalidOperationException("Служба zapret относится к другой папке — автоматический запуск отменён.");
                }

                _logger.Info("Восстанавливаю службу Windows zapret после проверки…");
                await _services.StartAndWaitAsync().ConfigureAwait(false);
                var after = _services.Query(_paths.RootPath);
                var snapshot = new ConnectionSnapshot(ConnectionKind.Service, after.InstalledStrategyFileName, 0, false);
                lock (_gate)
                {
                    _snapshot = snapshot;
                }

                Raise(snapshot, null, false);
                _logger.Ok("Служба zapret снова запущена.");
                return;
            }
            case ConnectionKind.Standalone:
            {
                if (previous.StrategyFileName == null ||
                    !strategies.TryGetValue(previous.StrategyFileName, out var strategy))
                {
                    throw new InvalidOperationException("Не удалось найти способ для восстановления подключения: " + previous.StrategyFileName);
                }

                _logger.Info("Восстанавливаю подключение после проверки…");
                await ConnectAsync(strategy, cancellationToken).ConfigureAwait(false);
                return;
            }
        }
    }

    /// <summary>Аварийная синхронная остановка при закрытии окна.</summary>
    public void Shutdown()
    {
        WinwsProcess? process;
        lock (_gate)
        {
            process = _process;
            _process = null;
            _snapshot = ConnectionSnapshot.None;
        }

        if (process != null)
        {
            process.Exited -= OnManagedProcessExited;
            try
            {
                process.Dispose();
            }
            catch
            {
            }

            _logger.Info("Запущенный приложением winws.exe остановлен при выходе.");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Shutdown();
    }

    private async Task StopCurrentForExclusiveUseAsync()
    {
        var info = _services.Query(_paths.RootPath);
        if (info.Exists && IsActiveState(info.State))
        {
            if (!info.IsOwnedByCurrentRepository)
            {
                throw new InvalidOperationException(
                    "Обнаружена работающая служба zapret из другой папки. Остановите её вручную или удалите, затем повторите.");
            }

            _logger.Info("Активна служба Windows zapret — временно останавливаю её для выбранного способа…");
            await _services.StopAndWaitAsync().ConfigureAwait(false);
            _logger.Info("Служба zapret остановлена (не удалена). После отключения её можно запустить снова.");
        }

        if (Snapshot.Kind == ConnectionKind.Standalone || Snapshot.Kind == ConnectionKind.Service)
        {
            await DetachAndStopProcessAsync().ConfigureAwait(false);
        }
    }

    private async Task DetachAndStopProcessAsync()
    {
        WinwsProcess? process;
        lock (_gate)
        {
            process = _process;
            _process = null;
            _snapshot = ConnectionSnapshot.None;
        }

        if (process != null)
        {
            process.Exited -= OnManagedProcessExited;
            await process.StopAsync().ConfigureAwait(false);
            process.Dispose();
        }
    }

    private async Task KillStrayWinwsAsync()
    {
        var ownExecutables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.GetFullPath(Path.Combine(_paths.RootPath, "bin", "winws.exe")),
            Path.GetFullPath(Path.Combine(_paths.RootPath, "bin", "winws2.exe"))
        };
        var candidates = Process.GetProcessesByName("winws").Concat(Process.GetProcessesByName("winws2")).ToList();
        foreach (var candidate in candidates)
        {
            string? path = null;
            try
            {
                path = candidate.MainModule?.FileName;
            }
            catch
            {
            }

            if (path != null && ownExecutables.Contains(Path.GetFullPath(path)))
            {
                try
                {
                    _logger.Warn($"Обнаружен оставшийся winws.exe (PID {candidate.Id}) из этой папки — останавливаю его.");
                    candidate.Kill(entireProcessTree: true);
                    using var timeout = new CancellationTokenSource(3000);
                    await candidate.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
                finally
                {
                    candidate.Dispose();
                }

                continue;
            }

            var pid = candidate.Id;
            candidate.Dispose();
            throw new InvalidOperationException(
                $"Обнаружен другой процесс winws.exe (PID {pid}), который не относится к этой сборке. Закройте его и повторите подключение.");
        }
    }

    private async Task CleanupFailedProcessAsync(WinwsProcess? process)
    {
        if (process == null)
        {
            return;
        }

        process.Exited -= OnManagedProcessExited;
        await process.StopAsync().ConfigureAwait(false);
        process.Dispose();
    }

    private string BuildStartError(Exception ex, WinwsProcess? process)
    {
        if (ex is InvalidOperationException && ex.Message.StartsWith("Не удалось запустить winws.exe:", StringComparison.Ordinal))
        {
            return ex.Message;
        }

        if (ex is ZapretStartException start)
        {
            var details = start.Details;
            if (string.IsNullOrWhiteSpace(details) && process != null)
            {
                details = process.ErrorTail + "\n" + process.OutputTail;
            }

            details = details?.Trim();
            if (!string.IsNullOrWhiteSpace(details))
            {
                var single = details.Replace("\r", " ").Replace("\n", " ").Trim();
                if (single.Length > 500)
                {
                    single = single[^500..];
                }

                return $"{ex.Message} {single}";
            }

            return ex.Message;
        }

        return ex.Message;
    }

    private void OnManagedProcessExited(WinwsProcess process, int exitCode)
    {
        bool wasManaged;
        string? strategy;
        lock (_gate)
        {
            wasManaged = ReferenceEquals(_process, process);
            if (!wasManaged)
            {
                return;
            }

            strategy = _snapshot.StrategyFileName;
            _process = null;
            _snapshot = ConnectionSnapshot.None;
        }

        var message = $"winws.exe неожиданно завершился (код {exitCode}). Обход отключён.";
        _logger.Error($"Процесс winws.exe для «{strategy}» завершился, код {exitCode}.");
        Raise(ConnectionSnapshot.None, message, true);
    }

    private void SetNoneAndRaise(string? message)
    {
        lock (_gate)
        {
            _snapshot = ConnectionSnapshot.None;
        }

        Raise(ConnectionSnapshot.None, message, false);
    }

    private void Raise(ConnectionSnapshot snapshot, string? message, bool unexpected)
    {
        try
        {
            StateChanged?.Invoke(new ConnectionChangedEventArgs
            {
                Snapshot = snapshot,
                Message = message,
                UnexpectedExit = unexpected
            });
        }
        catch
        {
        }
    }

    private static bool IsActiveState(WindowsServiceState state)
    {
        return state is WindowsServiceState.Running
            or WindowsServiceState.StartPending
            or WindowsServiceState.StopPending
            or WindowsServiceState.Paused
            or WindowsServiceState.PausePending
            or WindowsServiceState.ContinuePending;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(ConnectionManager));
        }
    }
}
