using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;

namespace ZapretControl.Core;

public sealed class UpdateDownloadProgress
{
    public required string Stage { get; init; }
    public long BytesReceived { get; init; }
    public long TotalBytes { get; init; }
    public double Percent { get; init; }
}

public sealed class PreparedUpdate
{
    public required string Version { get; init; }
    public required string WorkingDirectory { get; init; }
    public required string ArchivePath { get; init; }
    public required string PayloadRoot { get; init; }
    public required string AssetName { get; init; }
    public required string Sha256 { get; init; }
}

public sealed class UpdateInstallResult
{
    public required string InstalledVersion { get; init; }
    public required string BackupDirectory { get; init; }
    public required int NewOrUpdatedFiles { get; init; }
    public required int RemovedOldFiles { get; init; }
    public required int ReportsArchived { get; init; }
    public IReadOnlyList<string> PreservedFiles { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

public sealed class UpdateInstallException : Exception
{
    public UpdateInstallException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>
/// Скачивает официальный ZIP-релиз Flowseal, проверяет SHA-256 из GitHub API,
/// безопасно распаковывает и устанавливает поверх сборки, сохраняя данные пользователя.
/// </summary>
public sealed class UpdateInstaller
{
    public const string OfficialDownloadPrefix = "https://github.com/Flowseal/zapret-discord-youtube/releases/download/";
    private readonly HttpClient _http;

    public UpdateInstaller(HttpClient? httpClient = null)
    {
        _http = httpClient ?? UpdateService.CreateDefaultClient();
    }

    public static UpdateAsset? SelectWindowsArchive(UpdateCheckResult release)
    {
        return release.Assets.FirstOrDefault(a =>
            a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            && a.DownloadUrl.StartsWith(OfficialDownloadPrefix, StringComparison.OrdinalIgnoreCase));
    }

    public static string? GetSupportedDigest(UpdateAsset asset)
    {
        if (string.IsNullOrWhiteSpace(asset.Digest) || !asset.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var value = asset.Digest["sha256:".Length..].Trim();
        return value.Length == 64 && value.All(Uri.IsHexDigit) ? value.ToLowerInvariant() : null;
    }

    public async Task<PreparedUpdate> PrepareAsync(
        UpdateCheckResult release,
        string updatesDirectory,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!release.Success || !release.IsUpdateAvailable || !ZapretVersion.IsValid(release.LatestVersion))
        {
            throw new UpdateInstallException("Нет доступного обновления для установки.");
        }

        var version = release.LatestVersion!;
        var asset = SelectWindowsArchive(release)
                    ?? throw new UpdateInstallException("В официальном релизе нет подходящего ZIP-архива для Windows. Установка отменена.");
        if (!Uri.TryCreate(asset.DownloadUrl, UriKind.Absolute, out var assetUri)
            || assetUri.Scheme != Uri.UriSchemeHttps
            || !asset.DownloadUrl.StartsWith(OfficialDownloadPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new UpdateInstallException("Ссылка на архив не принадлежит официальному релизу Flowseal. Установка отменена.");
        }

        var assetName = Path.GetFileName(asset.Name);
        if (!assetName.Equals(asset.Name, StringComparison.Ordinal) || !assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            throw new UpdateInstallException("Недопустимое имя файла в релизе.");
        }

        var expectedSha = GetSupportedDigest(asset)
                          ?? throw new UpdateInstallException("GitHub не передал контрольную сумму SHA-256 для архива. Автоматическая установка отменена в целях безопасности.");
        var workDir = Path.Combine(updatesDirectory, version);
        Directory.CreateDirectory(workDir);
        var archivePath = Path.Combine(workDir, assetName);

        if (!File.Exists(archivePath) || new FileInfo(archivePath).Length != asset.SizeBytes || !FileHashMatches(archivePath, expectedSha))
        {
            await DownloadAndVerifyAsync(asset, archivePath, workDir, expectedSha, progress, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            progress?.Report(new UpdateDownloadProgress { Stage = "Архив уже скачан, проверяем целостность…", BytesReceived = asset.SizeBytes, TotalBytes = asset.SizeBytes, Percent = 100 });
        }

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new UpdateDownloadProgress { Stage = "Распаковываем официальный архив…", BytesReceived = asset.SizeBytes, TotalBytes = asset.SizeBytes, Percent = 100 });
        var stagingDirectory = Path.Combine(workDir, "staging");
        if (Directory.Exists(stagingDirectory))
        {
            Directory.Delete(stagingDirectory, true);
        }

        Directory.CreateDirectory(stagingDirectory);
        try
        {
            ExtractSafely(archivePath, stagingDirectory);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw new UpdateInstallException("Архив повреждён или имеет недопустимую структуру: " + ex.Message, ex);
        }

        var payloadRoot = stagingDirectory;
        var topFiles = Directory.GetFiles(stagingDirectory);
        var topDirs = Directory.GetDirectories(stagingDirectory);
        if (topFiles.Length == 0 && topDirs.Length == 1 && File.Exists(Path.Combine(topDirs[0], "service.bat")))
        {
            payloadRoot = topDirs[0];
        }

        ValidatePayload(payloadRoot, version);
        return new PreparedUpdate
        {
            Version = version,
            WorkingDirectory = workDir,
            ArchivePath = archivePath,
            PayloadRoot = payloadRoot,
            AssetName = assetName,
            Sha256 = expectedSha
        };
    }

    public UpdateInstallResult Install(
        PreparedUpdate package,
        string rootPath,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        rootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        ValidatePayload(package.PayloadRoot, package.Version);
        var oldVersion = ZapretInstalledVersion.Read(rootPath);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var backupDirectory = Path.Combine(package.WorkingDirectory, $"backup-{Sanitize(oldVersion)}-to-{package.Version}-{stamp}");
        Directory.CreateDirectory(backupDirectory);

        var payloadFiles = Directory.EnumerateFiles(package.PayloadRoot, "*", SearchOption.AllDirectories)
            .Select(path => NormalizeRelative(Path.GetRelativePath(package.PayloadRoot, path)))
            .ToList();
        var payloadSet = new HashSet<string>(payloadFiles, StringComparer.OrdinalIgnoreCase);
        var preserved = new List<string>();
        var toCopy = new List<string>();
        foreach (var relative in payloadFiles)
        {
            if (IsPreserved(relative, rootPath))
            {
                preserved.Add(relative);
            }
            else
            {
                toCopy.Add(relative);
            }
        }

        var stale = new List<string>();
        if (Directory.Exists(rootPath))
        {
            stale.AddRange(Directory.EnumerateFiles(rootPath, "general*.bat", SearchOption.TopDirectoryOnly)
                .Select(path => NormalizeRelative(Path.GetRelativePath(rootPath, path)))
                .Where(relative => !payloadSet.Contains(relative)));
        }

        foreach (var directoryName in new[] { "bin", "lua" })
        {
            var directory = Path.Combine(rootPath, directoryName);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            stale.AddRange(Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                .Select(path => NormalizeRelative(Path.GetRelativePath(rootPath, path)))
                .Where(relative => !payloadSet.Contains(relative)));
        }

        stale = stale.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var touched = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var copied = 0;
        var removed = 0;
        var reportsArchived = 0;
        foreach (var relative in toCopy.Concat(stale))
        {
            EnsureReplaceable(rootPath, relative);
        }

        try
        {
            foreach (var relative in toCopy.Concat(stale))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = SafeRootPath(rootPath, relative);
                if (touched.ContainsKey(relative))
                {
                    continue;
                }

                if (File.Exists(target))
                {
                    var backup = SafeRootPath(backupDirectory, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Copy(target, backup, true);
                    touched[relative] = true;
                }
                else
                {
                    touched[relative] = false;
                }
            }

            foreach (var relative in stale)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = SafeRootPath(rootPath, relative);
                if (File.Exists(target))
                {
                    File.Delete(target);
                    removed++;
                }
            }

            var index = 0;
            foreach (var relative in toCopy)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = SafeRootPath(package.PayloadRoot, relative);
                var target = SafeRootPath(rootPath, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(source, target, true);
                copied++;
                index++;
                progress?.Report(new UpdateDownloadProgress
                {
                    Stage = $"Устанавливаем файлы: {index} из {toCopy.Count}…",
                    Percent = toCopy.Count == 0 ? 100 : 100.0 * index / toCopy.Count
                });
            }

            if (!ZapretVersion.TryCompare(ZapretInstalledVersion.Read(rootPath), package.Version, out var compare) || compare != 0)
            {
                throw new UpdateInstallException("После установки версия в service.bat не совпала с версией релиза.");
            }

            if (!File.Exists(Path.Combine(rootPath, "bin", "winws2.exe")) && !File.Exists(Path.Combine(rootPath, "bin", "winws.exe")))
            {
                throw new UpdateInstallException("После установки не найден исполняемый файл обхода.");
            }
        }
        catch (Exception ex)
        {
            var rollbackErrors = Rollback(rootPath, backupDirectory, touched);
            if (ex is OperationCanceledException)
            {
                throw;
            }

            var message = rollbackErrors.Count == 0
                ? "Установка не завершена, изменения отменены. " + ex.Message
                : "Установка не завершена. " + ex.Message;
            if (rollbackErrors.Count > 0)
            {
                message += " Не удалось восстановить: " + string.Join("; ", rollbackErrors) + ". Резервная копия: " + backupDirectory;
            }

            throw new UpdateInstallException(message, ex);
        }

        try
        {
            var resultsDirectory = Path.Combine(rootPath, "utils", "test results");
            if (Directory.Exists(resultsDirectory))
            {
                var oldReports = Directory.GetFiles(resultsDirectory, "test_results_*.txt", SearchOption.TopDirectoryOnly);
                if (oldReports.Length > 0)
                {
                    var archive = Path.Combine(resultsDirectory, "archive-before-" + package.Version);
                    Directory.CreateDirectory(archive);
                    foreach (var report in oldReports)
                    {
                        File.Move(report, Path.Combine(archive, Path.GetFileName(report)), true);
                        reportsArchived++;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            warnings.Add("Не удалось перенести старые отчёты в архив: " + ex.Message);
        }

        return new UpdateInstallResult
        {
            InstalledVersion = package.Version,
            BackupDirectory = backupDirectory,
            NewOrUpdatedFiles = copied,
            RemovedOldFiles = removed,
            ReportsArchived = reportsArchived,
            PreservedFiles = preserved,
            Warnings = warnings
        };
    }

    private async Task DownloadAndVerifyAsync(
        UpdateAsset asset,
        string archivePath,
        string workDir,
        string expectedSha,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var partPath = archivePath + ".part";
        if (File.Exists(partPath))
        {
            File.Delete(partPath);
        }

        progress?.Report(new UpdateDownloadProgress { Stage = "Скачиваем официальный архив с GitHub…", BytesReceived = 0, TotalBytes = asset.SizeBytes, Percent = 0 });
        try
        {
            using var response = await _http.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateInstallException("GitHub вернул HTTP " + (int)response.StatusCode + " при скачивании архива.");
            }

            var finalUri = response.RequestMessage?.RequestUri;
            if (finalUri == null || finalUri.Scheme != Uri.UriSchemeHttps
                || !(finalUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                     || finalUri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
            {
                throw new UpdateInstallException("Архив перенаправлен на недопустимый адрес. Скачивание остановлено.");
            }

            var headerLength = response.Content.Headers.ContentLength;
            var total = headerLength ?? asset.SizeBytes;
            if (headerLength.HasValue && asset.SizeBytes > 0 && headerLength.Value != asset.SizeBytes)
            {
                throw new UpdateInstallException("Размер архива на GitHub не совпал с ожидаемым.");
            }

            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 131072, useAsync: true);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[131072];
            long received = 0;
            var lastReport = Stopwatch.StartNew();
            while (true)
            {
                var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                hash.AppendData(buffer, 0, read);
                received += read;
                if (lastReport.ElapsedMilliseconds >= 90)
                {
                    progress?.Report(new UpdateDownloadProgress
                    {
                        Stage = "Скачиваем официальный архив с GitHub…",
                        BytesReceived = received,
                        TotalBytes = total,
                        Percent = total > 0 ? Math.Min(100, received * 100.0 / total) : 0
                    });
                    lastReport.Restart();
                }
            }

            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            progress?.Report(new UpdateDownloadProgress { Stage = "Проверяем контрольную сумму SHA-256…", BytesReceived = received, TotalBytes = total, Percent = 100 });
            if (asset.SizeBytes > 0 && received != asset.SizeBytes)
            {
                throw new UpdateInstallException($"Скачано {received} байт вместо ожидаемых {asset.SizeBytes}.");
            }

            var actualSha = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (!actualSha.Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                throw new UpdateInstallException("Контрольная сумма SHA-256 скачанного архива не совпала с данными GitHub. Архив отклонён.");
            }
        }
        catch (Exception ex)
        {
            try
            {
                if (File.Exists(partPath))
                {
                    File.Delete(partPath);
                }
            }
            catch
            {
            }

            if (ex is OperationCanceledException)
            {
                throw;
            }

            if (ex is UpdateInstallException)
            {
                throw;
            }

            if (ex is HttpRequestException or IOException or TaskCanceledException)
            {
                throw new UpdateInstallException("Не удалось скачать архив обновления: " + ex.Message, ex);
            }

            throw;
        }

        File.Move(partPath, archivePath, true);
    }

    private static void ExtractSafely(string archivePath, string targetDirectory)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var root = Path.GetFullPath(targetDirectory) + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith('/'))
            {
                continue;
            }

            var name = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(name) || name.Split(Path.DirectorySeparatorChar).Any(part => part == ".."))
            {
                throw new InvalidDataException("Архив содержит недопустимый путь: " + entry.FullName);
            }

            var destination = Path.GetFullPath(Path.Combine(targetDirectory, name));
            if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Архив содержит путь за пределами папки установки: " + entry.FullName);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, true);
        }
    }

    private static void ValidatePayload(string payloadRoot, string expectedVersion)
    {
        if (!File.Exists(Path.Combine(payloadRoot, "service.bat")))
        {
            throw new UpdateInstallException("В архиве нет service.bat — это не релиз zapret-discord-youtube.");
        }

        if (!File.Exists(Path.Combine(payloadRoot, "bin", "winws2.exe")) && !File.Exists(Path.Combine(payloadRoot, "bin", "winws.exe")))
        {
            throw new UpdateInstallException("В архиве не найден bin\\winws2.exe или bin\\winws.exe.");
        }

        var archiveVersion = ZapretInstalledVersion.Read(payloadRoot);
        if (!ZapretVersion.TryCompare(archiveVersion, expectedVersion, out var compare) || compare != 0)
        {
            throw new UpdateInstallException($"Версия внутри архива ({archiveVersion}) не совпадает с версией релиза ({expectedVersion}).");
        }
    }

    private static bool IsPreserved(string relative, string rootPath)
    {
        var existing = Path.Combine(rootPath, relative);
        if (relative.StartsWith("lists\\", StringComparison.OrdinalIgnoreCase)
            && relative.EndsWith("-user.txt", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (relative.Equals("lists\\ipset-all.txt", StringComparison.OrdinalIgnoreCase)
            && File.Exists(existing) && new FileInfo(existing).Length > 64)
        {
            return true;
        }

        if (relative.StartsWith("utils\\test results\\", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (relative.StartsWith("utils\\", StringComparison.OrdinalIgnoreCase)
            && relative.EndsWith(".enabled", StringComparison.OrdinalIgnoreCase)
            && File.Exists(existing))
        {
            return true;
        }

        return false;
    }

    private static void EnsureReplaceable(string rootPath, string relative)
    {
        var target = SafeRootPath(rootPath, relative);
        if (!File.Exists(target))
        {
            return;
        }

        try
        {
            using var probe = new FileStream(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateInstallException(
                $"Файл «{relative}» занят другим процессом (чаще всего это загруженный драйвер WinDivert или запущенный winws). " +
                "Ни один файл не изменён. Нажмите «Удалить службы» и повторите установку. " + ex.Message, ex);
        }
    }

    private static List<string> Rollback(string rootPath, string backupDirectory, Dictionary<string, bool> touched)
    {
        var errors = new List<string>();
        foreach (var pair in touched.Reverse())
        {
            try
            {
                var target = SafeRootPath(rootPath, pair.Key);
                if (File.Exists(target))
                {
                    File.Delete(target);
                }

                if (pair.Value)
                {
                    var backup = SafeRootPath(backupDirectory, pair.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(backup, target, true);
                }
            }
            catch (Exception ex)
            {
                errors.Add(pair.Key + " (" + ex.Message + ")");
            }
        }

        return errors;
    }

    private static bool FileHashMatches(string path, string expectedSha)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).Equals(expectedSha, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string NormalizeRelative(string relative) => relative.Replace('/', '\\').TrimStart('\\');

    private static string SafeRootPath(string rootPath, string relative)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(rootPath, relative));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new UpdateInstallException("Недопустимый путь установки: " + relative);
        }

        return full;
    }

    private static string Sanitize(string value)
    {
        var chars = value.Select(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' ? c : '_').ToArray();
        return new string(chars);
    }
}
