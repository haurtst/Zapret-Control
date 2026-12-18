using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ZapretControl.Core;

public sealed class UpdateAsset
{
    public required string Name { get; init; }
    public required string DownloadUrl { get; init; }
    public long SizeBytes { get; init; }
    public string? Digest { get; init; }
}

public sealed class UpdateCheckResult
{
    public required string InstalledVersion { get; init; }
    public string? LatestVersion { get; init; }
    public bool Success { get; init; }
    public bool IsUpdateAvailable { get; init; }
    public bool IsLocalNewer { get; init; }
    public string? ReleaseUrl { get; init; }
    public string? ReleaseName { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }
    public string? ReleaseNotes { get; init; }
    public IReadOnlyList<UpdateAsset> Assets { get; init; } = Array.Empty<UpdateAsset>();
    public string? Source { get; init; }
    public string? Error { get; init; }
    public DateTime CheckedAt { get; init; } = DateTime.Now;

    public static UpdateCheckResult Failed(string installedVersion, string error)
    {
        return new UpdateCheckResult
        {
            InstalledVersion = installedVersion,
            Success = false,
            Error = error
        };
    }
}

/// <summary>Сравнение версий вида 1.10.2, v2.0.0, 2.0.0-beta.1.</summary>
public static class ZapretVersion
{
    private static readonly Regex AllowedRegex = new(@"^[vV]?\d+(?:\.\d+){0,3}(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$", RegexOptions.Compiled);

    public static bool IsValid(string? value) => TryParse(value, out _, out _);

    public static bool IsNewer(string? candidate, string? installed)
    {
        return TryCompare(candidate, installed, out var result) && result > 0;
    }

    public static bool TryCompare(string? left, string? right, out int result)
    {
        result = 0;
        if (!TryParse(left, out var leftNumbers, out var leftPre) ||
            !TryParse(right, out var rightNumbers, out var rightPre))
        {
            return false;
        }

        var length = Math.Max(leftNumbers.Length, rightNumbers.Length);
        for (var i = 0; i < length; i++)
        {
            var l = i < leftNumbers.Length ? leftNumbers[i] : 0;
            var r = i < rightNumbers.Length ? rightNumbers[i] : 0;
            if (l != r)
            {
                result = l.CompareTo(r);
                return true;
            }
        }

        if (leftPre.Length == 0 && rightPre.Length == 0)
        {
            result = 0;
            return true;
        }

        if (leftPre.Length == 0)
        {
            result = 1;
            return true;
        }

        if (rightPre.Length == 0)
        {
            result = -1;
            return true;
        }

        result = StringComparer.OrdinalIgnoreCase.Compare(leftPre, rightPre);
        return true;
    }

    private static bool TryParse(string? value, out int[] numbers, out string preRelease)
    {
        numbers = Array.Empty<int>();
        preRelease = string.Empty;
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 64 || !AllowedRegex.IsMatch(text))
        {
            return false;
        }

        text = text.TrimStart('v', 'V');
        var plus = text.IndexOf('+');
        if (plus >= 0)
        {
            text = text[..plus];
        }

        var dash = text.IndexOf('-');
        if (dash >= 0)
        {
            preRelease = text[(dash + 1)..];
            text = text[..dash];
        }

        var parts = text.Split('.');
        numbers = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>Определяет версию установленной сборки по service.bat (как это делает автор zapret).</summary>
public static class ZapretInstalledVersion
{
    private static readonly Regex ServiceBatVersion = new(@"^\s*set\s+""LOCAL_VERSION=([^""]+)""", RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.IgnoreCase);
    private static readonly Regex FolderVersion = new(@"-(\d+(?:\.\d+){1,3})(?:\\|/)?$", RegexOptions.Compiled);

    public static string Read(string rootPath)
    {
        try
        {
            var serviceBat = Path.Combine(rootPath, "service.bat");
            if (File.Exists(serviceBat))
            {
                var text = File.ReadAllText(serviceBat);
                var match = ServiceBatVersion.Match(text);
                if (match.Success && !string.IsNullOrWhiteSpace(match.Groups[1].Value))
                {
                    return match.Groups[1].Value.Trim();
                }
            }
        }
        catch
        {
        }

        var trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        var folder = FolderVersion.Match(trimmed);
        return folder.Success ? folder.Groups[1].Value : "неизвестно";
    }
}

/// <summary>
/// Проверяет последний релиз Flowseal/zapret-discord-youtube через GitHub API.
/// Если API недоступен (лимит, сеть), используется официальный .service/version.txt.
/// </summary>
public sealed class UpdateService
{
    public const string RepositoryUrl = "https://github.com/Flowseal/zapret-discord-youtube";
    public const string ReleasesApiUrl = "https://api.github.com/repos/Flowseal/zapret-discord-youtube/releases/latest";
    public const string VersionFileUrl = "https://raw.githubusercontent.com/Flowseal/zapret-discord-youtube/main/.service/version.txt";

    private readonly HttpClient _http;
    private readonly string _installedVersion;

    public UpdateService(string installedVersion, HttpClient? httpClient = null)
    {
        _installedVersion = installedVersion?.Trim() ?? string.Empty;
        _http = httpClient ?? CreateDefaultClient();
    }

    public static HttpClient CreateDefaultClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(8),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(5)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ZapretControl/1.1");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (!ZapretVersion.IsValid(_installedVersion))
        {
            return UpdateCheckResult.Failed(_installedVersion, "Не удалось определить установленную версию zapret по service.bat.");
        }

        string? apiProblem;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesApiUrl);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                apiProblem = "GitHub API вернул HTTP " + (int)response.StatusCode;
            }
            else
            {
                var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                var tag = ReadString(root, "tag_name") ?? ReadString(root, "name");
                if (ZapretVersion.IsValid(tag))
                {
                    var releaseName = ReadString(root, "name");
                    var releaseUrl = MakeReleaseUrl(ReadString(root, "html_url"), tag!);
                    DateTimeOffset? published = null;
                    var publishedRaw = ReadString(root, "published_at") ?? ReadString(root, "created_at");
                    if (DateTimeOffset.TryParse(publishedRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
                    {
                        published = parsed;
                    }

                    var notes = ReadString(root, "body");
                    var assets = new List<UpdateAsset>();
                    if (root.TryGetProperty("assets", out var assetsElement) && assetsElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var asset in assetsElement.EnumerateArray())
                        {
                            var assetUrl = ReadString(asset, "browser_download_url");
                            var assetName = ReadString(asset, "name");
                            if (!string.IsNullOrWhiteSpace(assetUrl) && !string.IsNullOrWhiteSpace(assetName) && IsGitHubUrl(assetUrl))
                            {
                                long size = 0;
                                if (asset.TryGetProperty("size", out var sizeElement) && sizeElement.TryGetInt64(out var parsedSize))
                                {
                                    size = parsedSize;
                                }

                                assets.Add(new UpdateAsset { Name = assetName, DownloadUrl = assetUrl, SizeBytes = size, Digest = ReadString(asset, "digest") });
                            }
                        }
                    }

                    return BuildSuccess(tag!.Trim(), releaseName, releaseUrl, published, notes, assets, "GitHub API");
                }

                apiProblem = "В ответе GitHub API нет корректной версии релиза.";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException or InvalidOperationException or FormatException)
        {
            apiProblem = ex is TaskCanceledException ? "GitHub API не ответил вовремя." : ex.Message;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var request = new HttpRequestMessage(HttpMethod.Get, VersionFileUrl);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var raw = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            var version = raw.Replace("\r", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            if (ZapretVersion.IsValid(version))
            {
                return BuildSuccess(version!, null, MakeReleaseUrl(null, version!), null, null, Array.Empty<UpdateAsset>(), "version.txt (резервный источник)");
            }

            return UpdateCheckResult.Failed(_installedVersion, "Официальный файл версии вернул неожиданное значение. " + apiProblem);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
        {
            var fallback = ex is TaskCanceledException ? "резервный источник не ответил вовремя" : ex.Message;
            return UpdateCheckResult.Failed(
                _installedVersion,
                $"Не удалось проверить обновления. GitHub API: {apiProblem}; резервный источник: {fallback}.");
        }
    }

    private UpdateCheckResult BuildSuccess(
        string latestVersion,
        string? releaseName,
        string? releaseUrl,
        DateTimeOffset? publishedAt,
        string? notes,
        IReadOnlyList<UpdateAsset> assets,
        string source)
    {
        ZapretVersion.TryCompare(latestVersion, _installedVersion, out var comparison);
        return new UpdateCheckResult
        {
            InstalledVersion = _installedVersion,
            LatestVersion = latestVersion,
            Success = true,
            IsUpdateAvailable = comparison > 0,
            IsLocalNewer = comparison < 0,
            ReleaseUrl = releaseUrl,
            ReleaseName = releaseName,
            PublishedAt = publishedAt,
            ReleaseNotes = notes,
            Assets = assets,
            Source = source
        };
    }

    private static string? ReadString(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
    }

    private static bool IsGitHubUrl(string value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
               && uri.Scheme == Uri.UriSchemeHttps
               && (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                   || uri.Host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase));
    }

    private static string MakeReleaseUrl(string? apiUrl, string version)
    {
        return IsGitHubUrl(apiUrl ?? string.Empty)
            ? apiUrl!
            : RepositoryUrl + "/releases/tag/" + Uri.EscapeDataString(version);
    }
}
