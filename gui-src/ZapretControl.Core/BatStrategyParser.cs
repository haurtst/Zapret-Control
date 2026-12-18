using System.Text;
using System.Text.RegularExpressions;

namespace ZapretControl.Core;

/// <summary>
/// Читает способы напрямую из BAT-файлов: находит запуск winws.exe, склеивает
/// строки с ^ и раскрывает переменные BIN/LISTS/GameFilter*, не запуская cmd.
/// </summary>
public sealed class BatStrategyParser
{
    private static readonly Regex VariableRegex = new(@"%([A-Za-z_][A-Za-z0-9_]*)%", RegexOptions.Compiled);
    private static readonly Regex RootVariableRegex = new(@"%~dp0", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex DesyncRegex = new(@"--(?:dpi-desync|lua-desync|desync)(?:=|\s+)([^\s""]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ExecutableRegex = new(@"winws2?\.exe", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AltRegex = new(@"^ALT(\d*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex FakeTlsRegex = new(@"^FAKE TLS AUTO(?: ALT(\d*))?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex SimpleFakeRegex = new(@"^SIMPLE FAKE(?: ALT(\d*))?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex GeneralGroupRegex = new(@"^general\s*\((.*)\)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex NotRecommendedRegex = new(@"^\s*::\s*NOT RECOMMENDED\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);

    public BatStrategyParser(string rootPath)
    {
        RootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
    }

    public string RootPath { get; }
    private string RootWithSlash => RootPath.EndsWith(Path.DirectorySeparatorChar)
        ? RootPath
        : RootPath + Path.DirectorySeparatorChar;

    public IReadOnlyList<Strategy> ParseAll()
    {
        var files = Directory.EnumerateFiles(RootPath, "*.bat", SearchOption.TopDirectoryOnly)
            .Where(p => !Path.GetFileName(p).StartsWith("service", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => Path.GetFileName(p), NaturalStringComparer.Instance)
            .ToList();

        var result = new List<Strategy>();
        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            try
            {
                result.Add(ParseFile(file, i));
            }
            catch (InvalidDataException)
            {
                // Файл без запуска winws.exe не является способом обхода.
            }
        }

        return result;
    }

    public Strategy ParseFile(string filePath, int sortIndex = 0)
    {
        var fullPath = Path.GetFullPath(filePath);
        var fileName = Path.GetFileName(fullPath);
        var lines = ReadAllLines(fullPath);
        var variables = CreateVariables();
        var firstInvocationLine = -1;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("::", StringComparison.Ordinal) ||
                trimmed.StartsWith("rem ", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ExecutableRegex.IsMatch(line))
            {
                firstInvocationLine = i;
                break;
            }

            CaptureSetVariable(line, variables);
        }

        if (firstInvocationLine < 0)
        {
            throw new InvalidDataException($"В файле {fileName} не найден запуск winws.exe.");
        }

        var logicalLine = ReadLogicalLine(lines, firstInvocationLine);
        var executable = ExecutableRegex.Match(logicalLine);
        if (!executable.Success)
        {
            throw new InvalidDataException($"В файле {fileName} не найден запуск winws.exe.");
        }

        var argsTemplate = logicalLine[(executable.Index + executable.Length)..].TrimStart();
        if (argsTemplate.StartsWith('"'))
        {
            argsTemplate = argsTemplate[1..];
        }

        argsTemplate = argsTemplate.Trim();
        if (argsTemplate.Length == 0)
        {
            throw new InvalidDataException($"В файле {fileName} отсутствуют аргументы winws.exe.");
        }

        var arguments = ExpandVariables(argsTemplate, variables, out var unresolved);
        if (unresolved.Count > 0)
        {
            // Переменные могут быть заданы после первого упоминания winws.exe — попробуем собрать их из всего файла.
            foreach (var line in lines)
            {
                CaptureSetVariable(line, variables);
            }

            arguments = ExpandVariables(argsTemplate, variables, out unresolved);
        }

        var desync = ReadDesyncMethods(arguments);
        var tags = desync.Select(PrettyMethodName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var metadata = ReadMetadata(fileName);
        var segments = 1 + Regex.Matches(arguments, @"(?:^|\s)--new(?:\s|$)").Count;
        string? warning = unresolved.Count > 0
            ? "Не раскрыты переменные: " + string.Join(", ", unresolved.Select(v => "%" + v + "%"))
            : null;

        return new Strategy
        {
            FileName = fileName,
            FilePath = fullPath,
            DisplayName = metadata.DisplayName,
            Family = metadata.Family,
            FamilyLabel = metadata.FamilyLabel,
            Description = metadata.Description,
            IsNotRecommended = NotRecommendedRegex.IsMatch(string.Join('\n', lines.Take(Math.Max(0, firstInvocationLine)))),
            IsExperimental = metadata.Family == StrategyFamily.Experimental,
            SortIndex = sortIndex,
            Arguments = arguments,
            ArgumentsTemplate = argsTemplate,
            WorkingDirectory = Path.Combine(RootPath, "bin"),
            ExecutableName = executable.Value.ToLowerInvariant(),
            DesyncMethods = desync,
            Tags = tags,
            SegmentCount = segments,
            ParseWarning = warning
        };
    }

    private Dictionary<string, string> CreateVariables()
    {
        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["BIN"] = Path.Combine(RootPath, "bin") + Path.DirectorySeparatorChar,
            ["LISTS"] = Path.Combine(RootPath, "lists") + Path.DirectorySeparatorChar
        };
        ReadYoutubeWsVariables(variables);

        var modeFile = Path.Combine(RootPath, "utils", "game_filter.enabled");
        var mode = File.Exists(modeFile)
            ? File.ReadLines(modeFile).FirstOrDefault()?.Trim().ToLowerInvariant() ?? string.Empty
            : string.Empty;
        const string range = "1024-65535";
        switch (mode)
        {
            case "all":
                variables["GameFilter"] = range;
                variables["GameFilterTCP"] = range;
                variables["GameFilterUDP"] = range;
                break;
            case "tcp":
                variables["GameFilter"] = range;
                variables["GameFilterTCP"] = range;
                variables["GameFilterUDP"] = "12";
                break;
            case "udp":
                variables["GameFilter"] = range;
                variables["GameFilterTCP"] = "12";
                variables["GameFilterUDP"] = range;
                break;
            default:
                variables["GameFilter"] = "12";
                variables["GameFilterTCP"] = "12";
                variables["GameFilterUDP"] = "12";
                break;
        }

        return variables;
    }

    private void ReadYoutubeWsVariables(Dictionary<string, string> variables)
    {
        const string baseOptions = "--wf-tcp-empty=1 --ipcache-hostname=1 --lua-init=@\"..\\lua\\wssize-compensate.lua\" --lua-init=@\"..\\lua\\wssize-retry.lua\"";
        const string baseProfile = "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello";
        const string disorder = "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero";
        const string disorder2 = "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero";
        const string fakeActions = "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero";
        variables["YoutubeWSOptions"] = string.Empty;
        variables["YoutubeWSProfile"] = string.Empty;
        if (!File.Exists(Path.Combine(RootPath, "bin", "winws2.exe")))
        {
            return;
        }

        var file = Path.Combine(RootPath, "utils", "youtube_ws.enabled");
        var mode = "ws-disorder";
        if (File.Exists(file))
        {
            mode = string.Empty;
            foreach (var line in File.ReadLines(file))
            {
                var match = Regex.Match(line, @"^\s*mode=([a-z0-9-]+)\s*$", RegexOptions.IgnoreCase);
                if (match.Success)
                {
                    mode = match.Groups[1].Value.ToLowerInvariant();
                    break;
                }
            }
        }

        if (mode.Length == 0 || mode == "disabled")
        {
            return;
        }

        var actions = mode switch
        {
            "ws-disorder" => disorder,
            "ws-disorder2" => disorder2,
            "ws-fake" => fakeActions,
            _ => null
        };
        if (actions == null)
        {
            return;
        }

        variables["YoutubeWSOptions"] = mode == "ws-fake" ? baseOptions + " --blob=gz:0x00000000" : baseOptions;
        variables["YoutubeWSProfile"] = baseProfile + " " + actions + " --new";
    }

    private static void CaptureSetVariable(string line, Dictionary<string, string> variables)
    {
        var trimmed = line.TrimStart();
        if (!trimmed.StartsWith("set ", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var assignment = trimmed[4..].TrimStart();
        if (assignment.StartsWith('"'))
        {
            assignment = assignment[1..];
            var closing = assignment.LastIndexOf('"');
            if (closing >= 0)
            {
                assignment = assignment[..closing];
            }
        }

        var equals = assignment.IndexOf('=');
        if (equals <= 0)
        {
            return;
        }

        var name = assignment[..equals].Trim();
        if (!Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]*$"))
        {
            return;
        }

        var value = assignment[(equals + 1)..];
        if (value.Contains("%~dp0", StringComparison.OrdinalIgnoreCase))
        {
            value = RootVariableRegex.Replace(value, RootVariableShellPlaceholder);
        }

        variables[name] = value;
    }

    // При разборе конкретного файла %~dp0 раскрывается в ExpandVariables; для set-переменных
    // сохраняем специальный маркер, чтобы не потерять путь к корню.
    private const string RootMarker = "\u0002ROOT\u0002";

    private static string RootVariableShellPlaceholder(Match match) => RootMarker;

    private string ExpandVariables(string input, Dictionary<string, string> variables, out List<string> unresolved)
    {
        var value = input.Replace("%%", "\u0001");
        for (var pass = 0; pass < 10; pass++)
        {
            value = RootVariableRegex.Replace(value, _ => RootWithSlash);
            value = value.Replace(RootMarker, RootWithSlash, StringComparison.Ordinal);
            var replaced = VariableRegex.Replace(value, match =>
                variables.TryGetValue(match.Groups[1].Value, out var found) ? found : match.Value);
            if (string.Equals(replaced, value, StringComparison.Ordinal))
            {
                break;
            }

            value = replaced;
        }

        value = value.Replace(RootMarker, RootWithSlash, StringComparison.Ordinal);
        value = value.Replace("\u0001", "%");
        value = Regex.Replace(value, @"[ \t]+", " ").Trim();
        unresolved = VariableRegex.Matches(value)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return value;
    }

    private static string ReadLogicalLine(string[] lines, int startLine)
    {
        var builder = new StringBuilder();
        var expectingContinuation = false;
        for (var i = startLine; i < lines.Length; i++)
        {
            var line = lines[i];
            if (expectingContinuation && string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var trimmedEnd = line.TrimEnd();
            var continues = trimmedEnd.EndsWith('^');
            if (continues)
            {
                trimmedEnd = trimmedEnd[..^1];
            }

            builder.Append(trimmedEnd);
            if (!continues)
            {
                break;
            }

            expectingContinuation = true;
            builder.Append(' ');
        }

        return builder.ToString();
    }

    private static string[] ReadAllLines(string filePath)
    {
        var bytes = File.ReadAllBytes(filePath);
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.Latin1.GetString(bytes);
        }

        return text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
    }

    private static IReadOnlyList<string> ReadDesyncMethods(string arguments)
    {
        var methods = new List<string>();
        foreach (Match match in DesyncRegex.Matches(arguments))
        {
            var token = match.Groups[1].Value.Split(':', 2)[0];
            foreach (var part in token.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!methods.Contains(part, StringComparer.OrdinalIgnoreCase))
                {
                    methods.Add(part);
                }
            }
        }

        return methods;
    }

    private static string PrettyMethodName(string method)
    {
        return method.ToLowerInvariant() switch
        {
            "fake" => "Fake",
            "multisplit" => "MultiSplit",
            "fakedsplit" => "FakeSplit",
            "hostfakesplit" => "HostFakeSplit",
            "multidisorder" => "MultiDisorder",
            "syndata" => "SYN data",
            _ => method
        };
    }

    private static StrategyMetadata ReadMetadata(string fileName)
    {
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        if (baseName.Equals("general", StringComparison.OrdinalIgnoreCase))
        {
            return new StrategyMetadata("General", StrategyFamily.Standard, "Стандартный", "Базовая стратегия из сборки");
        }

        var group = GeneralGroupRegex.Match(baseName);
        if (!group.Success)
        {
            return new StrategyMetadata(baseName, StrategyFamily.Other, "Другой", "Пользовательский BAT-файл");
        }

        var inner = group.Groups[1].Value.Trim();
        if (inner.Equals("EXP", StringComparison.OrdinalIgnoreCase))
        {
            return new StrategyMetadata("EXP", StrategyFamily.Experimental, "Экспериментальный", "Экспериментальная стратегия");
        }

        var alt = AltRegex.Match(inner);
        if (alt.Success)
        {
            var number = alt.Groups[1].Value;
            return new StrategyMetadata(
                string.IsNullOrEmpty(number) ? "ALT" : "ALT " + number,
                StrategyFamily.Alt,
                "Альтернативный",
                "Альтернативный набор правил");
        }

        var fakeTls = FakeTlsRegex.Match(inner);
        if (fakeTls.Success)
        {
            return new StrategyMetadata(
                FormatNamedAlt("FAKE TLS AUTO", fakeTls),
                StrategyFamily.FakeTls,
                "Fake TLS",
                "Подмена TLS-пакета");
        }

        var simpleFake = SimpleFakeRegex.Match(inner);
        if (simpleFake.Success)
        {
            return new StrategyMetadata(
                FormatNamedAlt("SIMPLE FAKE", simpleFake),
                StrategyFamily.SimpleFake,
                "Simple Fake",
                "Упрощённая стратегия с Fake");
        }

        return new StrategyMetadata("general (" + inner + ")", StrategyFamily.Other, "Другой", "Дополнительная стратегия");
    }

    private static string FormatNamedAlt(string prefix, Match match)
    {
        if (!match.Groups[1].Success)
        {
            return prefix;
        }

        var number = match.Groups[1].Value;
        return string.IsNullOrEmpty(number) ? prefix + " ALT" : $"{prefix} ALT {number}";
    }

    private readonly record struct StrategyMetadata(
        string DisplayName,
        StrategyFamily Family,
        string FamilyLabel,
        string Description);
}
