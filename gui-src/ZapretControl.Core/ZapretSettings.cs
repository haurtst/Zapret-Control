using System.Globalization;
using System.Text;

namespace ZapretControl.Core;

public enum GameFilterMode
{
    Disabled,
    Tcp,
    Udp,
    All
}

public enum IpsetFilterStatus
{
    Any,
    None,
    Loaded
}

/// <summary>Настройки game_filter.enabled из service.bat zapret 2.0.0.</summary>
public sealed class GameFilterSettings
{
    public const string DefaultRange = "1024-65535";
    public GameFilterMode Mode { get; init; } = GameFilterMode.Disabled;
    public string TcpRange { get; init; } = DefaultRange;
    public string UdpRange { get; init; } = DefaultRange;
    public string EffectiveTcpRange => Mode is GameFilterMode.All or GameFilterMode.Tcp ? TcpRange : "12";
    public string EffectiveUdpRange => Mode is GameFilterMode.All or GameFilterMode.Udp ? UdpRange : "12";
    public string ModeLabel => Mode switch
    {
        GameFilterMode.All => "Включён · TCP и UDP",
        GameFilterMode.Tcp => "Включён · только TCP",
        GameFilterMode.Udp => "Включён · только UDP",
        _ => "Выключен"
    };
}

public static class ZapretSettingsStore
{
    public const string DefaultYoutubeWsMode = "ws-disorder";
    public static readonly IReadOnlyList<string> YoutubeWsModes = new[] { "disabled", "ws-disorder", "ws-disorder2", "ws-fake" };

    public static bool TryNormalizePortRanges(string? input, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var compact = input.Replace(" ", string.Empty, StringComparison.Ordinal).Trim();
        var items = compact.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (items.Length == 0)
        {
            return false;
        }

        var result = new List<string>(items.Length);
        foreach (var item in items)
        {
            var parts = item.Split('-');
            if (parts.Length is < 1 or > 2 ||
                !TryPort(parts[0], out var start) ||
                (parts.Length == 2 && !TryPort(parts[1], out _)))
            {
                return false;
            }

            var end = parts.Length == 2 && TryPort(parts[1], out var parsedEnd) ? parsedEnd : start;
            if (start > end)
            {
                return false;
            }

            result.Add(parts.Length == 2 ? $"{start}-{end}" : start.ToString(CultureInfo.InvariantCulture));
        }

        normalized = string.Join(',', result);
        return true;
    }

    private static bool TryPort(string value, out int port)
    {
        port = 0;
        return value.Length is > 0 and <= 5 &&
               value[0] is >= '1' and <= '9' &&
               value.All(char.IsAsciiDigit) &&
               int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out port) &&
               port is >= 1 and <= 65535;
    }

    public static GameFilterSettings LoadGameFilter(string rootPath)
    {
        var file = Path.Combine(rootPath, "utils", "game_filter.enabled");
        var mode = GameFilterMode.Disabled;
        var tcp = GameFilterSettings.DefaultRange;
        var udp = GameFilterSettings.DefaultRange;
        var tcpCandidate = string.Empty;
        var udpCandidate = string.Empty;
        if (File.Exists(file))
        {
            foreach (var raw in File.ReadLines(file))
            {
                var line = raw.Trim();
                var eq = line.IndexOf('=');
                var key = (eq >= 0 ? line[..eq] : line).Trim().ToLowerInvariant();
                var value = eq >= 0 ? line[(eq + 1)..].Trim() : string.Empty;
                switch (key)
                {
                    case "mode":
                        mode = ParseMode(value);
                        break;
                    case "all":
                        mode = GameFilterMode.All;
                        break;
                    case "tcp":
                        if (value.Length == 0) mode = GameFilterMode.Tcp;
                        else tcpCandidate = value;
                        break;
                    case "udp":
                        if (value.Length == 0) mode = GameFilterMode.Udp;
                        else udpCandidate = value;
                        break;
                }
            }
        }

        if (TryNormalizePortRanges(tcpCandidate, out var parsedTcp)) tcp = parsedTcp;
        if (TryNormalizePortRanges(udpCandidate, out var parsedUdp)) udp = parsedUdp;
        if (mode is not (GameFilterMode.Disabled or GameFilterMode.Tcp or GameFilterMode.Udp or GameFilterMode.All))
        {
            mode = GameFilterMode.Disabled;
        }

        return new GameFilterSettings { Mode = mode, TcpRange = tcp, UdpRange = udp };
    }

    public static void SaveGameFilter(string rootPath, GameFilterMode mode, string tcpRange, string udpRange)
    {
        if (!TryNormalizePortRanges(tcpRange, out var tcp) || !TryNormalizePortRanges(udpRange, out var udp))
        {
            throw new ArgumentException("Укажите порты или диапазоны через запятую, например 1024-1934,1936-65535.");
        }

        var file = Path.Combine(rootPath, "utils", "game_filter.enabled");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var value = mode switch
        {
            GameFilterMode.All => "all",
            GameFilterMode.Tcp => "tcp",
            GameFilterMode.Udp => "udp",
            _ => "disabled"
        };
        File.WriteAllText(file, $"mode={value}\r\ntcp={tcp}\r\nudp={udp}\r\n", new UTF8Encoding(false));
    }

    private static GameFilterMode ParseMode(string value) => value.Trim().ToLowerInvariant() switch
    {
        "all" => GameFilterMode.All,
        "tcp" => GameFilterMode.Tcp,
        "udp" => GameFilterMode.Udp,
        _ => GameFilterMode.Disabled
    };

    public static string LoadYoutubeWsMode(string rootPath)
    {
        var file = Path.Combine(rootPath, "utils", "youtube_ws.enabled");
        if (!File.Exists(file))
        {
            return DefaultYoutubeWsMode;
        }

        var requested = string.Empty;
        foreach (var line in File.ReadLines(file))
        {
            var trimmed = line.Trim();
            var eq = trimmed.IndexOf('=');
            if (eq > 0 && trimmed[..eq].Trim().Equals("mode", StringComparison.OrdinalIgnoreCase))
            {
                requested = trimmed[(eq + 1)..].Trim().ToLowerInvariant();
                break;
            }
        }

        // Как и service.bat: отсутствующий файл = ws-disorder, неизвестное значение = disabled.
        return YoutubeWsModes.Contains(requested, StringComparer.OrdinalIgnoreCase) ? requested : "disabled";
    }

    public static void SaveYoutubeWsMode(string rootPath, string mode)
    {
        if (!YoutubeWsModes.Contains(mode, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Неизвестный режим YouTube WS: " + mode);
        }

        var file = Path.Combine(rootPath, "utils", "youtube_ws.enabled");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "mode=" + mode.ToLowerInvariant() + "\r\n", new UTF8Encoding(false));
    }

    public static bool IsAutoUpdateEnabled(string rootPath) =>
        File.Exists(Path.Combine(rootPath, "utils", "check_updates.enabled"));

    public static void SetAutoUpdateEnabled(string rootPath, bool enabled)
    {
        var file = Path.Combine(rootPath, "utils", "check_updates.enabled");
        if (enabled)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "ENABLED\r\n", new UTF8Encoding(false));
        }
        else if (File.Exists(file))
        {
            File.Delete(file);
        }
    }

    public static IpsetFilterStatus GetIpsetStatus(string rootPath)
    {
        var file = Path.Combine(rootPath, "lists", "ipset-all.txt");
        if (!File.Exists(file))
        {
            return IpsetFilterStatus.Any;
        }

        var lines = File.ReadLines(file).Take(100).ToList();
        if (lines.Count == 0)
        {
            return IpsetFilterStatus.Any;
        }

        return lines.Any(l => l.Contains("203.0.113.113/32", StringComparison.Ordinal))
            ? IpsetFilterStatus.None
            : IpsetFilterStatus.Loaded;
    }
}
