using System.Text.RegularExpressions;

namespace ZapretControl.Core;

/// <summary>Читает цели проверки из utils/targets.txt в том же формате, что и test zapret.ps1.</summary>
public sealed class TargetsParser
{
    private static readonly Regex TargetRegex = new(@"^\s*(\w+)\s*=\s*""(.+)""\s*$", RegexOptions.Compiled);
    private static readonly Regex SchemeRegex = new(@"^https?://", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex PathRegex = new(@"/.*$", RegexOptions.Compiled);
    private static readonly Regex GroupRegex = new(@"^(Discord|YouTube|Google|Cloudflare|Quad9)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public IReadOnlyList<TestTarget> ParseFile(string path)
    {
        if (!File.Exists(path))
        {
            return Array.Empty<TestTarget>();
        }

        var targets = new List<TestTarget>();
        foreach (var line in File.ReadLines(path))
        {
            var match = TargetRegex.Match(line);
            if (!match.Success)
            {
                continue;
            }

            var key = match.Groups[1].Value;
            var raw = match.Groups[2].Value.Trim();
            string? url = null;
            string host;
            if (raw.StartsWith("PING:", StringComparison.OrdinalIgnoreCase))
            {
                host = raw[5..].Trim();
            }
            else
            {
                url = raw;
                host = PathRegex.Replace(SchemeRegex.Replace(raw, string.Empty), string.Empty);
            }

            var groupMatch = GroupRegex.Match(key);
            var group = groupMatch.Success ? groupMatch.Groups[1].Value : "Другие";
            targets.Add(new TestTarget
            {
                Key = key,
                RawValue = raw,
                Url = url,
                Host = host,
                Group = NormalizeGroup(group)
            });
        }

        return targets;
    }

    private static string NormalizeGroup(string group)
    {
        if (group.Equals("YouTube", StringComparison.OrdinalIgnoreCase)) return "YouTube";
        if (group.Equals("Discord", StringComparison.OrdinalIgnoreCase)) return "Discord";
        if (group.Equals("Google", StringComparison.OrdinalIgnoreCase)) return "Google";
        if (group.Equals("Cloudflare", StringComparison.OrdinalIgnoreCase)) return "Cloudflare";
        if (group.Equals("Quad9", StringComparison.OrdinalIgnoreCase)) return "Quad9";
        return group;
    }
}
