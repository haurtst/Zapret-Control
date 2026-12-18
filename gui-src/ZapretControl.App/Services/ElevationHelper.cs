using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace ZapretControl.App.Services;

public static class ElevationHelper
{
    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool TryStartElevated(string executablePath, string workingDirectory, out string? error, string? arguments = null)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                WorkingDirectory = workingDirectory,
                UseShellExecute = true,
                Verb = "runas",
                Arguments = arguments ?? string.Empty
            };
            var process = Process.Start(startInfo);
            error = process == null ? "Не удалось запустить процесс с правами администратора." : null;
            return process != null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            error = "Запуск от имени администратора отменён.";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
