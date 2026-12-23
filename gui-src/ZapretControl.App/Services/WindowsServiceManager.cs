using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using ZapretControl.Core;

namespace ZapretControl.App.Services;

public enum WindowsServiceState
{
    Unknown,
    NotInstalled,
    Stopped,
    StartPending,
    StopPending,
    Running,
    ContinuePending,
    PausePending,
    Paused
}

public sealed class WindowsServiceInfo
{
    public bool Exists { get; init; }
    public WindowsServiceState State { get; init; }
    public uint ProcessId { get; init; }
    public string? ImagePath { get; init; }
    public string? InstalledStrategyFileName { get; init; }
    public bool IsOwnedByCurrentRepository { get; init; }
    public string? Error { get; init; }

    public bool IsRunning => State == WindowsServiceState.Running;
}

public sealed class ServiceControlException : Exception
{
    public ServiceControlException(string message, int errorCode) : base(message)
    {
        ErrorCode = errorCode;
    }

    public int ErrorCode { get; }
}

public sealed class ServiceRemovalReport
{
    public List<string> RemovedServices { get; } = new();
    public List<int> StoppedProcesses { get; } = new();
    public List<string> Errors { get; } = new();
    public string ToLogString() =>
        $"Удалены службы/драйверы: {(RemovedServices.Count == 0 ? "нет" : string.Join(", ", RemovedServices))}; " +
        $"остановлены процессы winws/winws2: {(StoppedProcesses.Count == 0 ? "нет" : string.Join(", ", StoppedProcesses))}" +
        (Errors.Count == 0 ? string.Empty : "; замечания: " + string.Join(" | ", Errors));
}

/// <summary>Минимальное управление службой zapret через advapi32, без запуска sc.exe.</summary>
public sealed class WindowsServiceManager
{
    private const string ServiceName = "zapret";
    private const uint ScManagerConnect = 0x0001;
    private const uint ScManagerCreateService = 0x0002;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceStart = 0x0010;
    private const uint ServiceStop = 0x0020;
    private const uint ServiceDelete = 0x00010000;
    private const int ScStatusProcessInfo = 0;
    private const uint ServiceControlStop = 0x00000001;
    private const int ErrorServiceDoesNotExist = 1060;
    private const int ErrorServiceAlreadyRunning = 1056;
    private const int ErrorServiceNotActive = 1062;
    private const int ErrorServiceCannotAcceptCtrl = 1061;
    private const int ErrorServiceMarkedForDelete = 1072;
    private const uint ServiceWin32OwnProcess = 0x10;
    private const uint ServiceAutoStart = 2;
    private const uint ServiceErrorNormal = 1;
    private const uint ServiceAllAccess = 0xF01FF;

    public WindowsServiceInfo Query(string rootPath)
    {
        string? imagePath = null;
        string? marker = null;
        var registryExists = false;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceName);
            if (key != null)
            {
                registryExists = true;
                imagePath = key.GetValue("ImagePath") as string;
                marker = key.GetValue("zapret-discord-youtube") as string;
            }
        }
        catch
        {
        }

        var installedStrategy = NormalizeMarker(marker);
        var owned = IsExecutableOwned(imagePath, rootPath);

        var scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            return new WindowsServiceInfo
            {
                Exists = registryExists,
                State = registryExists ? WindowsServiceState.Unknown : WindowsServiceState.NotInstalled,
                ImagePath = imagePath,
                InstalledStrategyFileName = installedStrategy,
                IsOwnedByCurrentRepository = owned,
                Error = "Не удалось открыть менеджер служб: " + new Win32Exception(error).Message
            };
        }

        var service = IntPtr.Zero;
        try
        {
            service = OpenService(scm, ServiceName, ServiceQueryStatus);
            if (service == IntPtr.Zero)
            {
                var error = Marshal.GetLastWin32Error();
                return new WindowsServiceInfo
                {
                    Exists = error == ErrorServiceDoesNotExist ? registryExists : true,
                    State = error == ErrorServiceDoesNotExist ? WindowsServiceState.NotInstalled : WindowsServiceState.Unknown,
                    ImagePath = imagePath,
                    InstalledStrategyFileName = installedStrategy,
                    IsOwnedByCurrentRepository = owned,
                    Error = error == ErrorServiceDoesNotExist ? null : "Не удалось открыть службу: " + new Win32Exception(error).Message
                };
            }

            if (!QueryServiceStatusEx(service, ScStatusProcessInfo, out var status, (uint)Marshal.SizeOf<ServiceStatusProcess>(), out _))
            {
                var error = Marshal.GetLastWin32Error();
                return new WindowsServiceInfo
                {
                    Exists = true,
                    State = WindowsServiceState.Unknown,
                    ImagePath = imagePath,
                    InstalledStrategyFileName = installedStrategy,
                    IsOwnedByCurrentRepository = owned,
                    Error = "Не удалось получить состояние службы: " + new Win32Exception(error).Message
                };
            }

            return new WindowsServiceInfo
            {
                Exists = true,
                State = MapState(status.CurrentState),
                ProcessId = status.ProcessId,
                ImagePath = imagePath,
                InstalledStrategyFileName = installedStrategy,
                IsOwnedByCurrentRepository = owned
            };
        }
        finally
        {
            if (service != IntPtr.Zero)
            {
                CloseServiceHandle(service);
            }

            CloseServiceHandle(scm);
        }
    }

    public async Task StopAndWaitAsync(int timeoutMilliseconds = 15000)
    {
        var scm = OpenSCManagerOrThrow();
        var service = IntPtr.Zero;
        try
        {
            service = OpenService(scm, ServiceName, ServiceStop | ServiceQueryStatus | ServiceStart);
            if (service == IntPtr.Zero)
            {
                var error = Marshal.GetLastWin32Error();
                if (error == ErrorServiceDoesNotExist)
                {
                    return;
                }

                throw new ServiceControlException("Не удалось открыть службу zapret для остановки: " + new Win32Exception(error).Message, error);
            }

            if (!QueryServiceStatusEx(service, ScStatusProcessInfo, out var status, (uint)Marshal.SizeOf<ServiceStatusProcess>(), out _))
            {
                var error = Marshal.GetLastWin32Error();
                throw new ServiceControlException("Не удалось узнать состояние службы zapret: " + new Win32Exception(error).Message, error);
            }

            if (status.CurrentState == 1)
            {
                return;
            }

            if (status.CurrentState != 3 && !ControlService(service, ServiceControlStop, out _))
            {
                var error = Marshal.GetLastWin32Error();
                if (error != ErrorServiceNotActive && error != ErrorServiceCannotAcceptCtrl)
                {
                    throw new ServiceControlException("Не удалось остановить службу zapret: " + new Win32Exception(error).Message, error);
                }
            }

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < timeoutMilliseconds)
            {
                await Task.Delay(180).ConfigureAwait(false);
                if (!QueryServiceStatusEx(service, ScStatusProcessInfo, out status, (uint)Marshal.SizeOf<ServiceStatusProcess>(), out _))
                {
                    var error = Marshal.GetLastWin32Error();
                    throw new ServiceControlException("Не удалось проверить остановку службы zapret: " + new Win32Exception(error).Message, error);
                }

                if (status.CurrentState == 1)
                {
                    return;
                }
            }

            throw new ServiceControlException("Служба zapret не остановилась за отведённое время.", 1460);
        }
        finally
        {
            if (service != IntPtr.Zero)
            {
                CloseServiceHandle(service);
            }

            CloseServiceHandle(scm);
        }
    }

    /// <summary>
    /// Аналог пункта «Remove Services» из service.bat: останавливает и удаляет zapret,
    /// завершает winws/winws2 и выгружает драйверы WinDivert/WinDivert14.
    /// </summary>
    public async Task<ServiceRemovalReport> RemoveZapretServicesAsync(int timeoutMilliseconds = 12000)
    {
        var report = new ServiceRemovalReport();
        await RemoveNamedAsync(ServiceName, report, timeoutMilliseconds).ConfigureAwait(false);
        foreach (var processName in new[] { "winws", "winws2" })
        {
            foreach (var process in System.Diagnostics.Process.GetProcessesByName(processName))
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        using var timeout = new CancellationTokenSource(3000);
                        await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                        report.StoppedProcesses.Add(process.Id);
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException)
                {
                    report.Errors.Add($"{processName} ({process.Id}): {ex.Message}");
                }
                finally
                {
                    process.Dispose();
                }
            }
        }

        await RemoveNamedAsync("WinDivert", report, timeoutMilliseconds).ConfigureAwait(false);
        await RemoveNamedAsync("WinDivert14", report, timeoutMilliseconds).ConfigureAwait(false);
        return report;
    }

    /// <summary>Создаёт автоматическую службу zapret для выбранного способа и запускает её.</summary>
    public void EnsureServiceCreationAccess()
    {
        var scm = OpenSCManager(null, null, ScManagerConnect | ScManagerCreateService);
        if (scm == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            throw new ServiceControlException(
                $"Недостаточно прав для создания службы zapret: {new Win32Exception(error).Message} (код {error}). Запустите Zapret Control от имени администратора. Текущее подключение не изменено.",
                error);
        }

        CloseServiceHandle(scm);
    }

    public async Task InstallServiceAsync(Strategy strategy, int timeoutMilliseconds = 15000)
    {
        if (!string.IsNullOrWhiteSpace(strategy.ParseWarning))
        {
            throw new InvalidOperationException("Способ не разобран: " + strategy.ParseWarning);
        }

        var executableName = string.IsNullOrWhiteSpace(strategy.ExecutableName) ? "winws.exe" : strategy.ExecutableName;
        var executable = Path.Combine(strategy.WorkingDirectory, executableName);
        if (!File.Exists(executable))
        {
            throw new FileNotFoundException("Не найден исполняемый файл способа: " + executable, executable);
        }

        var scm = OpenSCManager(null, null, ScManagerConnect | ScManagerCreateService);
        if (scm == IntPtr.Zero)
        {
            var openError = Marshal.GetLastWin32Error();
            throw new ServiceControlException(
                $"Не удалось открыть менеджер служб с правом создания: {new Win32Exception(openError).Message} (код {openError}).",
                openError);
        }

        var service = IntPtr.Zero;
        try
        {
            var binPath = $"\"{executable}\" --chdir {strategy.Arguments}";
            service = CreateService(scm, ServiceName, "zapret", ServiceAllAccess, ServiceWin32OwnProcess, ServiceAutoStart, ServiceErrorNormal, binPath, null, IntPtr.Zero, null, null, null);
            if (service == IntPtr.Zero)
            {
                var error = Marshal.GetLastWin32Error();
                throw new ServiceControlException($"Не удалось создать службу zapret: {new Win32Exception(error).Message} (код {error}).", error);
            }

            try
            {
                Registry.LocalMachine.SetValue(@"SYSTEM\CurrentControlSet\Services\zapret\zapret-discord-youtube", Path.GetFileNameWithoutExtension(strategy.FileName), RegistryValueKind.String);
            }
            catch
            {
                // Маркер нужен только GUI для отображения выбранного способа и не влияет на саму службу.
            }
        }
        finally
        {
            if (service != IntPtr.Zero) CloseServiceHandle(service);
            CloseServiceHandle(scm);
        }

        await StartAndWaitAsync(timeoutMilliseconds).ConfigureAwait(false);
    }

    public async Task StartAndWaitAsync(int timeoutMilliseconds = 15000)
    {
        var scm = OpenSCManagerOrThrow();
        var service = IntPtr.Zero;
        try
        {
            service = OpenService(scm, ServiceName, ServiceStart | ServiceQueryStatus);
            if (service == IntPtr.Zero)
            {
                var error = Marshal.GetLastWin32Error();
                throw new ServiceControlException("Не удалось открыть службу zapret для запуска: " + new Win32Exception(error).Message, error);
            }

            if (!QueryServiceStatusEx(service, ScStatusProcessInfo, out var status, (uint)Marshal.SizeOf<ServiceStatusProcess>(), out _))
            {
                var error = Marshal.GetLastWin32Error();
                throw new ServiceControlException("Не удалось узнать состояние службы zapret: " + new Win32Exception(error).Message, error);
            }

            if (status.CurrentState != 4 &&
                !StartService(service, 0, IntPtr.Zero))
            {
                var error = Marshal.GetLastWin32Error();
                if (error != ErrorServiceAlreadyRunning)
                {
                    throw new ServiceControlException("Не удалось запустить службу zapret: " + new Win32Exception(error).Message, error);
                }
            }

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < timeoutMilliseconds)
            {
                await Task.Delay(180).ConfigureAwait(false);
                if (!QueryServiceStatusEx(service, ScStatusProcessInfo, out status, (uint)Marshal.SizeOf<ServiceStatusProcess>(), out _))
                {
                    var error = Marshal.GetLastWin32Error();
                    throw new ServiceControlException("Не удалось проверить запуск службы zapret: " + new Win32Exception(error).Message, error);
                }

                if (status.CurrentState == 4)
                {
                    return;
                }

                if (status.CurrentState == 1)
                {
                    throw new ServiceControlException("Служба zapret остановилась во время запуска.", 1062);
                }
            }

            throw new ServiceControlException("Служба zapret не перешла в состояние «Работает» за отведённое время.", 1460);
        }
        finally
        {
            if (service != IntPtr.Zero)
            {
                CloseServiceHandle(service);
            }

            CloseServiceHandle(scm);
        }
    }

    private static IntPtr OpenSCManagerOrThrow()
    {
        var scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            throw new ServiceControlException("Не удалось открыть менеджер служб: " + new Win32Exception(error).Message, error);
        }

        return scm;
    }

    private static async Task RemoveNamedAsync(string name, ServiceRemovalReport report, int timeoutMilliseconds)
    {
        var scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero)
        {
            report.Errors.Add($"{name}: не удалось открыть менеджер служб (код {Marshal.GetLastWin32Error()})");
            return;
        }

        var service = IntPtr.Zero;
        try
        {
            service = OpenService(scm, name, ServiceStop | ServiceQueryStatus | ServiceDelete);
            if (service == IntPtr.Zero)
            {
                var openError = Marshal.GetLastWin32Error();
                if (openError == ErrorServiceDoesNotExist)
                {
                    return;
                }

                if (openError == ErrorServiceMarkedForDelete)
                {
                    report.RemovedServices.Add(name + " (уже помечена на удаление)");
                    return;
                }

                report.Errors.Add($"{name}: не удалось открыть службу (код {openError}: {new Win32Exception(openError).Message})");
                return;
            }

            if (QueryServiceStatusEx(service, ScStatusProcessInfo, out var status, (uint)Marshal.SizeOf<ServiceStatusProcess>(), out _))
            {
                if (status.CurrentState != 1)
                {
                    if (status.CurrentState != 3 && !ControlService(service, ServiceControlStop, out _))
                    {
                        var stopError = Marshal.GetLastWin32Error();
                        if (stopError != ErrorServiceNotActive && stopError != ErrorServiceCannotAcceptCtrl)
                        {
                            report.Errors.Add($"{name}: не удалось остановить (код {stopError}: {new Win32Exception(stopError).Message})");
                            return;
                        }
                    }

                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    var stopped = false;
                    while (watch.ElapsedMilliseconds < timeoutMilliseconds)
                    {
                        await Task.Delay(180).ConfigureAwait(false);
                        if (!QueryServiceStatusEx(service, ScStatusProcessInfo, out status, (uint)Marshal.SizeOf<ServiceStatusProcess>(), out _))
                        {
                            break;
                        }

                        if (status.CurrentState == 1)
                        {
                            stopped = true;
                            break;
                        }
                    }

                    if (!stopped)
                    {
                        report.Errors.Add($"{name}: служба не остановилась за {timeoutMilliseconds / 1000} с (возможно, драйвер используется другим процессом)");
                        return;
                    }
                }
            }

            if (!DeleteService(service))
            {
                var deleteError = Marshal.GetLastWin32Error();
                if (deleteError != ErrorServiceMarkedForDelete && deleteError != ErrorServiceDoesNotExist)
                {
                    report.Errors.Add($"{name}: не удалось удалить службу (код {deleteError}: {new Win32Exception(deleteError).Message})");
                    return;
                }
            }

            report.RemovedServices.Add(name);
        }
        finally
        {
            if (service != IntPtr.Zero)
            {
                CloseServiceHandle(service);
            }

            CloseServiceHandle(scm);
        }
    }

    private static string? NormalizeMarker(string? marker)
    {
        if (string.IsNullOrWhiteSpace(marker))
        {
            return null;
        }

        var value = Path.GetFileName(marker.Trim().Trim('"').Replace('/', '\\'));
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ? value : value + ".bat";
    }

    private static bool IsExecutableOwned(string? imagePath, string rootPath)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return false;
        }

        string executable;
        var trimmed = imagePath.TrimStart();
        if (trimmed.StartsWith('"'))
        {
            var closing = trimmed.IndexOf('"', 1);
            if (closing < 2)
            {
                return false;
            }

            executable = trimmed[1..closing];
        }
        else
        {
            var exeEnd = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeEnd < 0)
            {
                return false;
            }

            executable = trimmed[..(exeEnd + 4)];
        }

        try
        {
            var actual = Path.GetFullPath(executable);
            var expectedDirectory = Path.GetFullPath(Path.Combine(rootPath, "bin")) + Path.DirectorySeparatorChar;
            var actualDirectory = Path.GetDirectoryName(actual);
            if (actualDirectory == null || !(actualDirectory + Path.DirectorySeparatorChar).Equals(expectedDirectory, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var fileName = Path.GetFileName(actual);
            return fileName.Equals("winws.exe", StringComparison.OrdinalIgnoreCase)
                   || fileName.Equals("winws2.exe", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static WindowsServiceState MapState(uint state)
    {
        return state switch
        {
            1 => WindowsServiceState.Stopped,
            2 => WindowsServiceState.StartPending,
            3 => WindowsServiceState.StopPending,
            4 => WindowsServiceState.Running,
            5 => WindowsServiceState.ContinuePending,
            6 => WindowsServiceState.PausePending,
            7 => WindowsServiceState.Paused,
            _ => WindowsServiceState.Unknown
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
        public uint ProcessId;
        public uint ServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr manager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatusEx(
        IntPtr service,
        int infoLevel,
        out ServiceStatusProcess buffer,
        uint bufferSize,
        out uint bytesNeeded);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr service, uint control, out ServiceStatus status);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DeleteService(IntPtr service);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartService(IntPtr service, int argumentCount, IntPtr arguments);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateService(
        IntPtr database,
        string name,
        string? displayName,
        uint desiredAccess,
        uint serviceType,
        uint startType,
        uint errorControl,
        string binaryPathName,
        string? loadOrderGroup,
        IntPtr tagId,
        string? dependencies,
        string? serviceStartName,
        string? password);
}
