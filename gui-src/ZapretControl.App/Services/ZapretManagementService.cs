using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using ZapretControl.Core;

namespace ZapretControl.App.Services;

public enum DiagnosticSeverity
{
    Ok,
    Info,
    Warning,
    Error
}

public sealed record DiagnosticCheck(string Title, string Detail, DiagnosticSeverity Severity);

public sealed record FakeFileInfo(string FileName, string Sha256);

public sealed record ActiveFakesSnapshot(
    string? DiscordFile,
    string? GameFile,
    IReadOnlyList<FakeFileInfo> FakeFiles);

public sealed record IpsetUpdateResult(int LineCount, IpsetFilterStatus PreviousStatus, bool ResetToLoaded);

public enum HostsCheckOutcome
{
    UpToDate,
    NeedsUpdate
}

public sealed record HostsCheckResult(HostsCheckOutcome Outcome, string Message, string DownloadedPath);

/// <summary>Операции раздела «Сервис и настройки», соответствующие пунктам service.bat 2.0.0.</summary>
public sealed class ZapretManagementService
{
    public const string IpsetUrl = "https://raw.githubusercontent.com/Flowseal/zapret-discord-youtube/refs/heads/main/.service/ipset-service.txt";
    public const string HostsUrl = "https://raw.githubusercontent.com/Flowseal/zapret-discord-youtube/refs/heads/main/.service/hosts";
    public const string ConfigTestsScriptRelativePath = @"utils\test zapret.ps1";
    private readonly HttpClient _http;

    public ZapretManagementService(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("ZapretControl/1.4");
        }
    }

    public static ActiveFakesSnapshot InspectFakes(string rootPath)
    {
        var bin = Path.Combine(rootPath, "bin");
        var discordFile = MatchFake(bin, Path.Combine(bin, "ACTIVE_DISCORD_UDP.bin"));
        var gameFile = MatchFake(bin, Path.Combine(bin, "ACTIVE_GAME_UDP.bin"));
        var fakes = new List<FakeFileInfo>();
        if (Directory.Exists(bin))
        {
            foreach (var path in Directory.EnumerateFiles(bin, "*.bin").OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(path);
                if (name.StartsWith("ACTIVE_", StringComparison.OrdinalIgnoreCase)) continue;
                fakes.Add(new FakeFileInfo(name, HashFile(path)));
            }
        }

        return new ActiveFakesSnapshot(discordFile, gameFile, fakes);
    }

    private static string? MatchFake(string bin, string activePath)
    {
        if (!File.Exists(activePath)) return null;
        var activeHash = HashFile(activePath);
        foreach (var candidate in Directory.EnumerateFiles(bin, "*.bin"))
        {
            if (Path.GetFileName(candidate).StartsWith("ACTIVE_", StringComparison.OrdinalIgnoreCase)) continue;
            if (HashFile(candidate).Equals(activeHash, StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetFileName(candidate);
            }
        }

        return null;
    }

    public static string ReplaceFake(string rootPath, bool gameTarget, string sourceFileName)
    {
        var bin = Path.Combine(rootPath, "bin");
        var source = Path.GetFullPath(Path.Combine(bin, sourceFileName));
        if (!Path.GetDirectoryName(source)!.Equals(Path.GetFullPath(bin), StringComparison.OrdinalIgnoreCase) ||
            !source.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(source).StartsWith("ACTIVE_", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(source))
        {
            throw new InvalidOperationException("Выбранный файл фейка не найден в папке bin.");
        }

        var destination = Path.Combine(bin, gameTarget ? "ACTIVE_GAME_UDP.bin" : "ACTIVE_DISCORD_UDP.bin");
        File.Copy(source, destination, true);
        return Path.GetFileName(source);
    }

    private static string HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static IpsetFilterStatus SwitchIpset(string rootPath, IpsetFilterStatus target)
    {
        var current = ZapretSettingsStore.GetIpsetStatus(rootPath);
        if (target == current) return current;
        var list = Path.Combine(rootPath, "lists", "ipset-all.txt");
        var backup = list + ".backup";
        Directory.CreateDirectory(Path.GetDirectoryName(list)!);

        if (current == IpsetFilterStatus.Loaded)
        {
            File.Copy(list, backup, true);
            File.WriteAllText(list, target == IpsetFilterStatus.None ? "203.0.113.113/32\r\n" : string.Empty, new UTF8Encoding(false));
            return target;
        }

        if (target == IpsetFilterStatus.Loaded)
        {
            if (!File.Exists(backup))
            {
                throw new InvalidOperationException("Резервная копия ipset не найдена. Сначала нажмите «Обновить IPSet».");
            }

            File.Copy(backup, list, true);
            return target;
        }

        File.WriteAllText(list, target == IpsetFilterStatus.None ? "203.0.113.113/32\r\n" : string.Empty, new UTF8Encoding(false));
        return target;
    }

    public async Task<IpsetUpdateResult> UpdateIpsetAsync(string rootPath, CancellationToken cancellationToken = default)
    {
        var previous = ZapretSettingsStore.GetIpsetStatus(rootPath);
        var content = await _http.GetStringAsync(IpsetUrl, cancellationToken).ConfigureAwait(false);
        var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 100 || !lines.Any(l => l.Contains('/')) || lines.Any(l => l.Contains("<html", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("Сервер вернул не список IP-подсетей. Текущий ipset не изменён.");
        }

        var lists = Path.Combine(rootPath, "lists");
        Directory.CreateDirectory(lists);
        var list = Path.Combine(lists, "ipset-all.txt");
        var backup = list + ".backup";
        if (previous == IpsetFilterStatus.Loaded && File.Exists(list))
        {
            File.Copy(list, backup, true);
        }

        var temp = list + ".download-" + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temp, string.Join("\r\n", lines) + "\r\n", new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            File.Move(temp, list, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }

        return new IpsetUpdateResult(lines.Length, previous, previous != IpsetFilterStatus.Loaded);
    }

    public async Task<HostsCheckResult> CheckHostsAsync(AppPaths paths, CancellationToken cancellationToken = default)
    {
        var requestUrl = HostsUrl + "?t=" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
        var downloaded = await _http.GetStringAsync(requestUrl, cancellationToken).ConfigureAwait(false);
        var repoLines = downloaded.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (repoLines.Length == 0) throw new InvalidDataException("Сервер вернул пустой hosts.");
        var file = Path.Combine(paths.DataDirectory, "hosts-update.txt");
        await File.WriteAllTextAsync(file, downloaded, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        var systemHosts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
        var current = File.Exists(systemHosts) ? await File.ReadAllTextAsync(systemHosts, cancellationToken).ConfigureAwait(false) : string.Empty;
        var first = repoLines[0];
        var last = repoLines[^1];
        var upToDate = current.Contains(first, StringComparison.OrdinalIgnoreCase) && current.Contains(last, StringComparison.OrdinalIgnoreCase);
        return upToDate
            ? new HostsCheckResult(HostsCheckOutcome.UpToDate, "Системный hosts уже содержит актуальные записи из официального репозитория.", file)
            : new HostsCheckResult(HostsCheckOutcome.NeedsUpdate, "Официальный hosts отличается от системного. Откройте скачанный и системный файлы и перенесите недостающие записи вручную.", file);
    }

    public static async Task<List<DiagnosticCheck>> RunDiagnosticsAsync(AppPaths paths, bool isAdmin, CancellationToken cancellationToken = default)
    {
        var checks = new List<DiagnosticCheck>();
        void Add(string title, string detail, DiagnosticSeverity severity) => checks.Add(new DiagnosticCheck(title, detail, severity));
        Add("Папка zapret", paths.RootPath, DiagnosticSeverity.Info);

        var servicesOutput = await RunCommandAsync("sc.exe", "query", cancellationToken).ConfigureAwait(false);
        if (!servicesOutput.Ok) Add("Список служб", servicesOutput.Error ?? "Не удалось получить список служб.", DiagnosticSeverity.Warning);
        var services = servicesOutput.Output;
        Add("Base Filtering Engine", services.Contains("SERVICE_NAME: BFE", StringComparison.OrdinalIgnoreCase) && ServiceBlock(services, "BFE").Contains("RUNNING", StringComparison.OrdinalIgnoreCase) ? "Служба BFE работает — фильтрация пакетов доступна." : "Служба BFE не запущена. Она необходима для работы zapret.", services.Contains("SERVICE_NAME: BFE", StringComparison.OrdinalIgnoreCase) ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning);

        var proxyEnabled = false;
        var proxyServer = string.Empty;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            proxyEnabled = Convert.ToInt32(key?.GetValue("ProxyEnable") ?? 0) == 1;
            proxyServer = key?.GetValue("ProxyServer") as string ?? string.Empty;
        }
        catch { }
        Add("Системный прокси", proxyEnabled ? $"Прокси включён: {proxyServer}. Убедитесь, что он действителен, или отключите его." : "Прокси не включён.", proxyEnabled ? DiagnosticSeverity.Warning : DiagnosticSeverity.Ok);

        var netshShow = await RunCommandAsync("netsh.exe", "interface tcp show global", cancellationToken).ConfigureAwait(false);
        var tsLine = netshShow.Output.Split('\n').FirstOrDefault(l => l.Contains("timestamp", StringComparison.OrdinalIgnoreCase) || l.Contains("времени", StringComparison.OrdinalIgnoreCase));
        var tsEnabled = tsLine != null && (tsLine.Contains("enabled", StringComparison.OrdinalIgnoreCase) || tsLine.Contains("включ", StringComparison.OrdinalIgnoreCase));
        if (!tsEnabled)
        {
            var enable = isAdmin ? await RunCommandAsync("netsh.exe", "interface tcp set global timestamps=enabled", cancellationToken).ConfigureAwait(false) : new CommandOutput(false, string.Empty, "нужны права администратора");
            Add("TCP timestamps", enable.Ok ? "TCP timestamps были выключены и успешно включены." : "TCP timestamps выключены; автоматически включить не удалось: " + enable.Error, enable.Ok ? DiagnosticSeverity.Ok : DiagnosticSeverity.Warning);
        }
        else Add("TCP timestamps", "Включены — проверка пройдена.", DiagnosticSeverity.Ok);

        var processes = string.Join(",", Process.GetProcesses().Select(p => { try { return p.ProcessName; } catch { return string.Empty; } }).Where(n => n.Length > 0));
        Add("Adguard", processes.Contains("AdguardSvc", StringComparison.OrdinalIgnoreCase) ? "Найден процесс Adguard — он может мешать Discord." : "Конфликтующий процесс Adguard не найден.", processes.Contains("AdguardSvc", StringComparison.OrdinalIgnoreCase) ? DiagnosticSeverity.Error : DiagnosticSeverity.Ok);
        Add("Killer", services.Contains("SERVICE_NAME: Killer", StringComparison.OrdinalIgnoreCase) || services.Contains("Killer", StringComparison.OrdinalIgnoreCase) ? "Найдены службы Killer — возможен конфликт с zapret." : "Conflicting Killer services не найдены.", services.Contains("Killer", StringComparison.OrdinalIgnoreCase) ? DiagnosticSeverity.Error : DiagnosticSeverity.Ok);
        var intelConflict = services.Contains("Connectivity", StringComparison.OrdinalIgnoreCase) && services.Contains("Network", StringComparison.OrdinalIgnoreCase);
        Add("Intel Connectivity", intelConflict ? "Найдена служба Intel Connectivity Network — возможен конфликт." : "Конфликтующих служб Intel не найдено.", intelConflict ? DiagnosticSeverity.Error : DiagnosticSeverity.Ok);
        var checkpoint = services.Contains("TracSrvWrapper", StringComparison.OrdinalIgnoreCase) || services.Contains("EPWD", StringComparison.OrdinalIgnoreCase);
        Add("Check Point", checkpoint ? "Найдены службы Check Point — возможен конфликт." : "Службы Check Point не найдены.", checkpoint ? DiagnosticSeverity.Error : DiagnosticSeverity.Ok);
        var smartbyte = services.Contains("SmartByte", StringComparison.OrdinalIgnoreCase);
        Add("SmartByte", smartbyte ? "Найдены службы SmartByte — возможен конфликт." : "Службы SmartByte не найдены.", smartbyte ? DiagnosticSeverity.Error : DiagnosticSeverity.Ok);

        var cyrillic = paths.RootPath.Any(c => c is >= '\u0400' and <= '\u04FF');
        Add("Путь без кириллицы", cyrillic ? "Путь содержит кириллицу. При проблемах перенесите zapret в другую папку." : "Кириллица в пути не найдена.", cyrillic ? DiagnosticSeverity.Warning : DiagnosticSeverity.Ok);
        var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        var inOneDrive = !string.IsNullOrWhiteSpace(oneDrive) && paths.RootPath.StartsWith(oneDrive, StringComparison.OrdinalIgnoreCase);
        Add("OneDrive", inOneDrive ? "Папка zapret находится в OneDrive — возможны проблемы." : "Папка zapret не находится в OneDrive.", inOneDrive ? DiagnosticSeverity.Error : DiagnosticSeverity.Ok);
        var sysFile = Path.Combine(paths.BinDirectory, "WinDivert64.sys");
        Add("Драйвер WinDivert", File.Exists(sysFile) ? "bin\\WinDivert64.sys найден." : "bin\\WinDivert64.sys не найден.", File.Exists(sysFile) ? DiagnosticSeverity.Ok : DiagnosticSeverity.Error);
        var vpns = ExtractServiceNames(services).Where(n => n.Contains("VPN", StringComparison.OrdinalIgnoreCase) || n.Contains("HappService", StringComparison.OrdinalIgnoreCase) || n.StartsWith("WireGuard", StringComparison.OrdinalIgnoreCase) || n.StartsWith("warp-svc", StringComparison.OrdinalIgnoreCase)).ToList();
        Add("VPN", vpns.Count > 0 ? "Найдены VPN-службы: " + string.Join(", ", vpns) + ". Они могут конфликтовать с zapret." : "VPN-службы не обнаружены.", vpns.Count > 0 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Ok);
        Add("Безопасный DNS (DoH)", CheckDohEnabled() ? "DNS-over-HTTPS настроен в Windows." : "DoH в Windows не обнаружен. Настройте шифрованный DNS в браузере или Windows 11.", DiagnosticSeverity.Warning);
        Add("hosts", HostsHasYoutubeConflict() ? "Системный hosts содержит youtube.com или youtu.be — это может мешать YouTube." : "Записей YouTube в системном hosts не найдено.", HostsHasYoutubeConflict() ? DiagnosticSeverity.Warning : DiagnosticSeverity.Ok);
        var winws2 = Process.GetProcessesByName("winws2").Any(p => { try { return !p.HasExited; } catch { return false; } });
        var windivertRunning = services.Contains("SERVICE_NAME: WinDivert", StringComparison.OrdinalIgnoreCase) && ServiceBlock(services, "WinDivert").Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
        Add("Активный обход", winws2 ? "winws2.exe запущен — обход работает." : "winws2.exe не запущен.", winws2 ? DiagnosticSeverity.Ok : DiagnosticSeverity.Info);
        Add("Драйвер WinDivert", !winws2 && windivertRunning ? "WinDivert запущен, но winws2.exe не работает. Нажмите «Удалить службы», чтобы освободить драйвер." : windivertRunning ? "Служба WinDivert активна вместе с winws2.exe." : "Активная служба WinDivert не обнаружена.", !winws2 && windivertRunning ? DiagnosticSeverity.Warning : DiagnosticSeverity.Ok);
        var conflicts = new[] { "GoodbyeDPI", "discordfix_zapret", "winws1", "winws2" }.Where(n => services.Contains("SERVICE_NAME: " + n, StringComparison.OrdinalIgnoreCase)).ToList();
        Add("Другие обходы", conflicts.Count > 0 ? "Найдены конкурирующие службы: " + string.Join(", ", conflicts) + ". Возможен конфликт драйверов." : "Конкурирующих служб обхода не найдено.", conflicts.Count > 0 ? DiagnosticSeverity.Error : DiagnosticSeverity.Ok);
        return checks;
    }

    private static string ServiceBlock(string scOutput, string name)
    {
        var blocks = scOutput.Split(new[] { "\r\n\r\n", "\n\n" }, StringSplitOptions.RemoveEmptyEntries);
        return blocks.FirstOrDefault(b => b.Contains("SERVICE_NAME: " + name, StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
    }

    private static IEnumerable<string> ExtractServiceNames(string scOutput) =>
        scOutput.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("SERVICE_NAME:", StringComparison.OrdinalIgnoreCase)).Select(l => l["SERVICE_NAME:".Length..].Trim());

    private static bool CheckDohEnabled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Dnscache\InterfaceSpecificParameters");
            if (key == null) return false;
            foreach (var name in key.GetSubKeyNames())
            {
                using var sub = key.OpenSubKey(name);
                if (sub?.GetValue("DohFlags") is int flags && flags > 0) return true;
            }
        }
        catch { }
        return false;
    }

    private static bool HostsHasYoutubeConflict()
    {
        try
        {
            var hosts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
            if (!File.Exists(hosts)) return false;
            return File.ReadLines(hosts).Any(l => !l.TrimStart().StartsWith('#') && (l.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) || l.Contains("youtu.be", StringComparison.OrdinalIgnoreCase)));
        }
        catch { return false; }
    }

    private sealed record CommandOutput(bool Ok, string Output, string? Error);

    private static async Task<CommandOutput> RunCommandAsync(string executable, string arguments, CancellationToken cancellationToken)
    {
        try
        {
            var psi = new ProcessStartInfo(executable, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var process = Process.Start(psi);
            if (process == null) return new CommandOutput(false, string.Empty, "не удалось запустить " + executable);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var output = await outputTask.ConfigureAwait(false);
            var error = await errorTask.ConfigureAwait(false);
            return new CommandOutput(process.ExitCode == 0, output, process.ExitCode == 0 ? null : error.Trim());
        }
        catch (Exception ex)
        {
            return new CommandOutput(false, string.Empty, ex.Message);
        }
    }

    public static async Task<IReadOnlyList<string>> ClearDiscordCacheAsync(CancellationToken cancellationToken = default)
    {
        var messages = new List<string>();
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var variants = new[] { ("Discord", "discord"), ("DiscordPTB", "discordptb"), ("DiscordCanary", "discordcanary"), ("DiscordDevelopment", "discorddevelopment") };
        var found = 0;
        foreach (var (processName, folder) in variants)
        {
            var dir = Path.Combine(appData, folder);
            if (!Directory.Exists(dir)) continue;
            found++;
            foreach (var process in Process.GetProcessesByName(processName))
            {
                try
                {
                    if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false); }
                    messages.Add($"{processName}: процесс закрыт");
                }
                catch (Exception ex) { messages.Add($"{processName}: не удалось закрыть — {ex.Message}"); }
                finally { process.Dispose(); }
            }

            foreach (var cache in new[] { "Cache", "Code Cache", "GPUCache" })
            {
                var path = Path.Combine(dir, cache);
                if (!Directory.Exists(path)) continue;
                try { Directory.Delete(path, true); messages.Add($"{folder}\\{cache}: очищено"); }
                catch (Exception ex) { messages.Add($"{folder}\\{cache}: ошибка — {ex.Message}"); }
            }
        }

        if (found == 0) messages.Add("Установки Discord не найдены в профиле пользователя.");
        return messages;
    }
}
