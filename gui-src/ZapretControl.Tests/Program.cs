using System.Net;
using System.Net.Http;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using ZapretControl.Core;

namespace ZapretControl.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var root = args.Length > 0 ? Path.GetFullPath(args[0]) : FindRoot();
        Console.WriteLine("Корень zapret: " + root);
        if (args.Contains("--self-test-settings"))
        {
            return RunSettingsSelfTest(root);
        }
        var inspectIndex = Array.IndexOf(args, "--inspect-root");
        if (inspectIndex >= 0 && inspectIndex + 1 < args.Length)
        {
            var checkRoot = Path.GetFullPath(args[inspectIndex + 1]);
            var parsed = new BatStrategyParser(checkRoot).ParseAll();
            Console.WriteLine($"Способов: {parsed.Count}; предупреждений: {parsed.Count(s => s.ParseWarning != null)}");
            foreach (var s in parsed)
            {
                Console.WriteLine($"{s.FileName} | {s.DisplayName} | exe={s.ExecutableName} | segments={s.SegmentCount} | tags={string.Join(",", s.Tags)} | warning={s.ParseWarning}");
            }
            return parsed.Count > 0 && parsed.All(s => s.ParseWarning == null) ? 0 : 1;
        }

        var installIndex = Array.IndexOf(args, "--install-official");
        if (installIndex >= 0 && installIndex + 2 < args.Length)
        {
            var targetRoot = Path.GetFullPath(args[installIndex + 1]);
            var updatesDirectory = Path.GetFullPath(args[installIndex + 2]);
            var installed = ZapretInstalledVersion.Read(targetRoot);
            Console.WriteLine($"Песочница: {targetRoot}; установлена версия {installed}");
            var live = new UpdateService(installed).CheckAsync().GetAwaiter().GetResult();
            if (!live.Success || !live.IsUpdateAvailable || live.LatestVersion == null)
            {
                Console.WriteLine("Обновление недоступно: " + (live.Error ?? live.LatestVersion));
                return 3;
            }

            var installer = new UpdateInstaller();
            var progress = new SyncProgress<UpdateDownloadProgress>();
            var package = installer.PrepareAsync(live, updatesDirectory, progress).GetAwaiter().GetResult();
            Console.WriteLine($"Скачан и проверен {package.AssetName}, SHA-256={package.Sha256}");
            var installedResult = installer.Install(package, targetRoot, progress);
            Console.WriteLine($"Установлено {installedResult.InstalledVersion}: файлов={installedResult.NewOrUpdatedFiles}, удалено={installedResult.RemovedOldFiles}, сохранено={installedResult.PreservedFiles.Count}, отчётов в архиве={installedResult.ReportsArchived}");
            Console.WriteLine("Backup: " + installedResult.BackupDirectory);
            var after = new BatStrategyParser(targetRoot).ParseAll();
            Console.WriteLine($"После установки: версия {ZapretInstalledVersion.Read(targetRoot)}, способов {after.Count}, предупреждений {after.Count(s => s.ParseWarning != null)}, движок {after.FirstOrDefault()?.ExecutableName}");
            return after.Count > 0 && after.All(s => s.ParseWarning == null) ? 0 : 4;
        }

        if (args.Contains("--live", StringComparer.OrdinalIgnoreCase))
        {
            return RunLiveUpdateCheck(root);
        }
        try
        {
            TestParsing(root);
            TestGameFilterAndSpaceInPath(root);
            TestTargets(root);
            TestExistingReports(root);
            TestRoundTripAndClassification(root);
            TestHealthThresholds();
            TestUpdates(root);
            TestResourcePings(root);
            TestUpdateInstaller(root);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("НЕОБРАБОТАННАЯ ОШИБКА: " + ex);
            return 2;
        }

        Console.WriteLine();
        Console.WriteLine($"Итог: {_passed} проверок пройдено, {_failed} ошибок.");
        return _failed == 0 ? 0 : 1;
    }

    private static void TestParsing(string root)
    {
        Console.WriteLine("\n[Парсер способов]");
        var parser = new BatStrategyParser(root);
        var strategies = parser.ParseAll();
        Equal(22, strategies.Count, "Количество способов");
        True(strategies.All(s => s.ParseWarning == null), "Нет нераскрытых переменных");
        True(strategies.All(s => !s.Arguments.Contains('%')), "В аргументах не осталось %");
        True(strategies.All(s => s.SegmentCount >= 5), "У каждого способа есть несколько правил");
        True(strategies.All(s => s.WorkingDirectory.Equals(Path.Combine(root, "bin"), StringComparison.OrdinalIgnoreCase)), "Рабочая папка — bin");

        var general = strategies.Single(s => s.FileName == "general.bat");
        Equal("General", general.DisplayName, "Имя General");
        Equal(StrategyFamily.Standard, general.Family, "Семейство General");
        Equal(9, general.SegmentCount, "Число правил General");
        True(general.Arguments.Contains("--dpi-desync=multisplit"), "General содержит multisplit");
        True(general.Arguments.Contains("\"" + Path.Combine(root, "lists", "list-general.txt") + "\""), "Путь list-general раскрыт");
        True(general.Arguments.Contains("8443,1024-65535 --wf-udp=443,19294-19344,50000-50100,1024-65535"), "GameFilter=all раскрыт в TCP/UDP");

        var altNoNumber = strategies.Single(s => s.FileName == "general (ALT).bat");
        Equal("ALT", altNoNumber.DisplayName, "Имя ALT без номера");
        var alt11 = strategies.Single(s => s.FileName == "general (ALT11).bat");
        Equal("ALT 11", alt11.DisplayName, "Имя ALT 11");
        Equal(StrategyFamily.Alt, alt11.Family, "Семейство ALT 11");
        True(alt11.Tags.SequenceEqual(new[] { "Fake", "MultiSplit" }), "Теги ALT 11");
        var exp = strategies.Single(s => s.FileName == "general (EXP).bat");
        Equal("EXP", exp.DisplayName, "Имя EXP");
        Equal(StrategyFamily.Experimental, exp.Family, "Семейство EXP");
        True(exp.IsExperimental, "EXP помечен экспериментальным");

        var fakeAutoAlt2 = strategies.Single(s => s.FileName == "general (FAKE TLS AUTO ALT2).bat");
        Equal("FAKE TLS AUTO ALT 2", fakeAutoAlt2.DisplayName, "Имя FAKE TLS AUTO ALT 2");
        Equal(StrategyFamily.FakeTls, fakeAutoAlt2.Family, "Семейство FAKE TLS AUTO ALT 2");
        var fakeAutoAlt = strategies.Single(s => s.FileName == "general (FAKE TLS AUTO ALT).bat");
        Equal("FAKE TLS AUTO ALT", fakeAutoAlt.DisplayName, "Имя FAKE TLS AUTO ALT");
        var simpleAlt2 = strategies.Single(s => s.FileName == "general (SIMPLE FAKE ALT2).bat");
        Equal("SIMPLE FAKE ALT 2", simpleAlt2.DisplayName, "Имя SIMPLE FAKE ALT 2");
        Equal(StrategyFamily.SimpleFake, simpleAlt2.Family, "Семейство SIMPLE FAKE ALT 2");

        var alt5 = strategies.Single(s => s.FileName == "general (ALT5).bat");
        True(alt5.IsNotRecommended, "ALT5 помечен NOT RECOMMENDED");
        Equal(1, strategies.Count(s => s.IsNotRecommended), "Один способ с пометкой NOT RECOMMENDED");
        True(strategies.Any(s => s.DesyncMethods.Contains("multidisorder")), "Распознан multidisorder");
        True(strategies.Any(s => s.DesyncMethods.Contains("syndata")), "Распознан syndata");
        True(strategies.Any(s => s.DesyncMethods.Contains("hostfakesplit")), "Распознан hostfakesplit");

        var names = strategies.Select(s => s.FileName).ToList();
        Equal("general (ALT).bat", names[0], "Первый по natural sort");
        True(names.IndexOf("general (ALT2).bat") < names.IndexOf("general (ALT10).bat"), "ALT2 раньше ALT10");
        Equal("general.bat", names[^1], "general.bat последний");
    }

    private static void TestGameFilterAndSpaceInPath(string root)
    {
        Console.WriteLine("\n[GameFilter и путь с пробелом]");
        var temp = CreateTempDirectory(root, "Zapret Control Parser ");
        Directory.CreateDirectory(Path.Combine(temp, "utils"));
        try
        {
            File.Copy(Path.Combine(root, "general.bat"), Path.Combine(temp, "general.bat"));
            var parser = new BatStrategyParser(temp);
            var disabled = parser.ParseAll().Single();
            True(disabled.Arguments.Contains("--wf-tcp=80,443,2053,2083,2087,2096,8443,12 --wf-udp=443,19294-19344,50000-50100,12"), "GameFilter выключен без файла");
            True(disabled.Arguments.Contains("\"" + Path.Combine(temp, "lists", "list-general.txt") + "\""), "Путь с пробелами раскрыт внутри кавычек");
            True(disabled.Arguments.Contains("\"" + Path.Combine(temp, "bin", "quic_initial_www_google_com.bin") + "\""), "Путь bin с пробелами раскрыт");

            File.WriteAllText(Path.Combine(temp, "utils", "game_filter.enabled"), "tcp\n");
            var tcp = parser.ParseAll().Single();
            True(tcp.Arguments.Contains("8443,1024-65535 --wf-udp=443,19294-19344,50000-50100,12"), "GameFilter=tcp");

            File.WriteAllText(Path.Combine(temp, "utils", "game_filter.enabled"), "udp\n");
            var udp = parser.ParseAll().Single();
            True(udp.Arguments.Contains("8443,12 --wf-udp=443,19294-19344,50000-50100,1024-65535"), "GameFilter=udp");
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }

    private static void TestTargets(string root)
    {
        Console.WriteLine("\n[Цели проверки]");
        var targets = new TargetsParser().ParseFile(Path.Combine(root, "utils", "targets.txt"));
        Equal(16, targets.Count, "Всего целей");
        Equal(12, targets.Count(t => !t.IsPingOnly), "URL-целей");
        Equal(4, targets.Count(t => t.IsPingOnly), "Ping-only целей");
        Equal(36, targets.Where(t => !t.IsPingOnly).Count() * 3, "HTTP/TLS проверок");
        var discord = targets.Single(t => t.Key == "DiscordMain");
        Equal("https://discord.com", discord.Url, "URL DiscordMain");
        Equal("discord.com", discord.Host, "Хост DiscordMain");
        Equal("Discord", discord.Group, "Группа DiscordMain");
        var dns = targets.Single(t => t.Key == "CloudflareDNS1111");
        Equal("1.1.1.1", dns.Host, "Ping-only хост");
        Equal("Cloudflare", dns.Group, "Группа Cloudflare");
        var youtube = targets.Single(t => t.Key == "YouTubeVideoRedirect");
        Equal("YouTube", youtube.Group, "Группа YouTube");
        Equal("redirector.googlevideo.com", youtube.Host, "Хост YouTubeVideoRedirect");
    }

    private static void TestExistingReports(string root)
    {
        Console.WriteLine("\n[Существующие отчёты]");
        var snapshot = ReportStore.Load(Path.Combine(root, "utils", "test results"));
        Equal(9, snapshot.Reports.Count, "Количество отчётов");
        Equal("test_results_2026-12-19_04-21-06.txt", snapshot.LatestReport?.FileName, "Самый свежий отчёт");
        Equal(22, snapshot.LatestReport?.Results.Count, "Способов в свежем отчёте");
        Equal(22, snapshot.LatestByStrategy.Count, "Способов с результатами после объединения");
        var alt11 = snapshot.LatestByStrategy["general (ALT11).bat"];
        Equal(35, alt11.HttpOk, "ALT11 HTTP OK");
        Equal(1, alt11.HttpError, "ALT11 HTTP ERR");
        Equal(36, alt11.UrlChecks, "ALT11 всего проверок");
        Equal(16, alt11.PingOk, "ALT11 Ping OK");
        Equal(StrategyHealth.AlmostWorks, alt11.Health, "ALT11 health");
        Equal(36, snapshot.LatestByStrategy["general (ALT).bat"].HttpOk, "ALT: 36 OK");
        Equal(StrategyHealth.Works, snapshot.LatestByStrategy["general (ALT).bat"].Health, "ALT Works");
        True(snapshot.LatestByStrategy.All(pair => pair.Value.TestedAt == snapshot.LatestReport!.Timestamp), "Все 22 способа взяты из свежего отчёта");
        Equal(9, snapshot.LatestByStrategy.Values.Count(r => r.Health == StrategyHealth.Works), "Works: 9");
        Equal(2, snapshot.LatestByStrategy.Values.Count(r => r.Health == StrategyHealth.AlmostWorks), "AlmostWorks: 2");
        Equal(9, snapshot.LatestByStrategy.Values.Count(r => r.Health == StrategyHealth.Unstable), "Unstable: 9");
        Equal(1, snapshot.LatestByStrategy.Values.Count(r => r.Health == StrategyHealth.NotWorking), "NotWorking: 1");
        Equal("CloudflareDNS1111", alt11.Targets.Single(t => t.TargetKey == "CloudflareDNS1111").TargetKey, "Ping-only строка разобрана");
        True(!alt11.Targets.Single(t => t.TargetKey == "CloudflareDNS1111").HasHttp, "У ping-only нет HTTP-токенов");
        True(alt11.Targets.Single(t => t.TargetKey == "CloudflareDNS1111").IsPingOk, "Ping-only успешен");
        Equal(12, alt11.Targets.Count(t => t.HasHttp), "URL-целей в отчёте");

        var board = StrategyEvaluator.Evaluate(new BatStrategyParser(root).ParseAll(), snapshot);
        Equal("general (ALT).bat", board.RecommendedStrategyFileName, "Рекомендуемый способ");
        Equal(22, board.Evaluations.Count, "Оценок способов");
        True(!board.Find("general (ALT4).bat")!.IsOutdated, "ALT4 больше не устаревший");
        True(board.Find("general (ALT).bat")!.IsRecommended, "ALT recommended");
        True(!board.Find("general (ALT11).bat")!.IsRecommended, "ALT11 больше не recommended");
        True(!board.Find("general (ALT5).bat")!.IsRecommended, "ALT5 не recommended");
        Console.WriteLine("  Распределение по последним известным результатам:");
        foreach (var group in board.Evaluations.GroupBy(e => e.Result?.Health ?? StrategyHealth.Untested).OrderBy(g => g.Key))
        {
            Console.WriteLine($"    {StrategyText.HealthLabel(group.Key),-16} {group.Count(),2}");
        }
    }

    private static void TestRoundTripAndClassification(string root)
    {
        Console.WriteLine("\n[Сохранение отчёта и классификация curl]");
        var temp = CreateTempDirectory(root, "zapret-control-tests-");
        Directory.CreateDirectory(temp);
        try
        {
            var targets = new List<TestTarget>
            {
                new() { Key = "DiscordMain", RawValue = "https://discord.com", Url = "https://discord.com", Host = "discord.com", Group = "Discord" },
                new() { Key = "PingOnly", RawValue = "PING:1.1.1.1", Host = "1.1.1.1", Group = "Cloudflare" }
            };
            var okTarget = new TargetResult
            {
                TargetKey = "DiscordMain",
                PingText = "42 ms",
                Checks =
                {
                    new HttpCheckResult { Protocol = "HTTP", Outcome = "OK" },
                    new HttpCheckResult { Protocol = "TLS1.2", Outcome = "OK" },
                    new HttpCheckResult { Protocol = "TLS1.3", Outcome = "OK" }
                }
            };
            var pingTarget = new TargetResult { TargetKey = "PingOnly", PingText = "Timeout" };
            var results = new List<StrategyTestResult>
            {
                new() { StrategyFileName = "general.bat", TestedAt = DateTime.MinValue, Targets = { okTarget, pingTarget } },
                new() { StrategyFileName = "general (ALT2).bat", TestedAt = DateTime.MinValue, LaunchError = "Тестовая ошибка запуска" }
            };
            var when = new DateTime(2027, 1, 2, 3, 4, 5, DateTimeKind.Local);
            var saved = ReportWriter.Save(temp, results, targets, when);
            True(File.Exists(saved.FilePath), "Файл отчёта создан");
            Equal("test_results_2027-01-02_03-04-05.txt", saved.FileName, "Имя файла отчёта");
            Equal("general.bat", saved.BestStrategyFileName, "Лучший способ в сохранённом отчёте");

            var snapshot = ReportStore.Load(temp);
            Equal(1, snapshot.Reports.Count, "Загружен один отчёт");
            var loadedOk = snapshot.LatestByStrategy["general.bat"];
            Equal(3, loadedOk.HttpOk, "OK после сохранения");
            Equal(2, loadedOk.PingTotal, "PingTotal после сохранения");
            Equal(1, loadedOk.PingOk, "PingOk учитывает только успешные");
            Equal(1, loadedOk.PingFail, "PingFail после сохранения");
            Equal(StrategyHealth.Works, loadedOk.Health, "Health после сохранения");
            var loadedError = snapshot.LatestByStrategy["general (ALT2).bat"];
            Equal("Тестовая ошибка запуска", loadedError.LaunchError, "Ошибка запуска после сохранения");
            Equal(StrategyHealth.LaunchFailed, loadedError.Health, "Health ошибки запуска");
            Equal(saved.FilePath, loadedOk.ReportFilePath, "Путь отчёта проставлен");

            var second = ReportWriter.Save(temp, new List<StrategyTestResult>(), targets, when);
            Equal("test_results_2027-01-02_03-04-05_2.txt", second.FileName, "Второй отчёт в ту же секунду не перезаписывает первый");

            var ok = TestEngine.Classify("HTTP", 0, "200", "");
            Equal("OK", ok.Outcome, "curl exit 0 → OK");
            var timeout = TestEngine.Classify("TLS1.3", 28, "000", "curl: (28) Operation timed out after 4000 milliseconds");
            Equal("ERROR", timeout.Outcome, "curl timeout → ERROR");
            var ssl = TestEngine.Classify("TLS1.2", 60, "000", "curl: (60) SSL certificate problem: self-signed certificate");
            Equal("SSL", ssl.Outcome, "Ошибка сертификата → SSL");
            var unsupported = TestEngine.Classify("TLS1.3", 35, "000", "TLS version not supported");
            Equal("UNSUP", unsupported.Outcome, "TLS не поддерживается → UNSUP");
            var dns = TestEngine.Classify("HTTP", 6, "000", "curl: (6) Could not resolve host: discord.com");
            Equal("SSL", dns.Outcome, "DNS-ошибка классифицируется как SSL, как в исходном скрипте");
        }
        finally
        {
            if (Directory.Exists(temp))
            {
                Directory.Delete(temp, true);
            }
        }
    }

    private static void TestHealthThresholds()
    {
        Console.WriteLine("\n[Пороги статусов]");
        StrategyTestResult Make(int ok, int total = 36, bool launchError = false)
        {
            var checks = Enumerable.Range(0, total).Select(i => new HttpCheckResult { Protocol = "HTTP", Outcome = i < ok ? "OK" : "ERROR" }).ToList();
            return new StrategyTestResult
            {
                StrategyFileName = "x.bat",
                TestedAt = DateTime.Now,
                LaunchError = launchError ? "fail" : null,
                Targets = { new TargetResult { TargetKey = "T", Checks = checks, PingText = "10 ms" } }
            };
        }

        Equal(StrategyHealth.Works, Make(36).Health, "36/36 → Works");
        Equal(StrategyHealth.AlmostWorks, Make(35).Health, "35/36 → AlmostWorks");
        Equal(StrategyHealth.AlmostWorks, Make(33).Health, "33/36 → AlmostWorks");
        Equal(StrategyHealth.Unstable, Make(32).Health, "32/36 → Unstable");
        Equal(StrategyHealth.Unstable, Make(27).Health, "27/36 → Unstable");
        Equal(StrategyHealth.NotWorking, Make(26).Health, "26/36 → NotWorking");
        Equal(StrategyHealth.LaunchFailed, Make(36, launchError: true).Health, "Ошибка запуска → LaunchFailed");
        Equal(StrategyHealth.Untested, new StrategyTestResult { StrategyFileName = "x", TestedAt = DateTime.Now }.Health, "Пустой результат → Untested");
        Equal("Работает", StrategyText.HealthLabel(StrategyHealth.Works), "Русская подпись Works");
    }

    private static void TestUpdates(string root)
    {
        Console.WriteLine("\n[Обновления zapret]");
        Equal("1.10.2", ZapretInstalledVersion.Read(root), "Версия из service.bat");
        True(ZapretVersion.IsNewer("2.0.0", "1.10.2"), "2.0.0 новее 1.10.2");
        True(ZapretVersion.IsNewer("1.10.10", "1.10.2"), "1.10.10 новее 1.10.2 (числовое сравнение)");
        True(!ZapretVersion.IsNewer("1.10.1", "1.10.2"), "1.10.1 не новее 1.10.2");
        True(ZapretVersion.TryCompare("v2.0.0", "2.0.0", out var same) && same == 0, "v2.0.0 равно 2.0.0");
        True(ZapretVersion.TryCompare("2.0.0", "2.0.0-beta.1", out var stable) && stable > 0, "Стабильная 2.0.0 новее prerelease");
        True(!ZapretVersion.IsValid("latest"), "Некорректная версия отклоняется");

        const string releaseJson = """
        {
          "tag_name": "2.0.0",
          "name": "2.0.0",
          "html_url": "https://github.com/Flowseal/zapret-discord-youtube/releases/tag/2.0.0",
          "published_at": "2026-12-03T11:34:31Z",
          "body": "Обсуждение релиза\r\n* Переход на zapret2\r\n* Новые стратегии",
          "assets": [
            {"name":"zapret-discord-youtube-2.0.0.zip","browser_download_url":"https://github.com/Flowseal/zapret-discord-youtube/releases/download/2.0.0/zapret-discord-youtube-2.0.0.zip","size":1795254,"digest":"sha256:d684dd566ff286a4c4fc5615e06455058859f01e98142e2853468a9509ac3d70"}
          ]
        }
        """;
        var api = new UpdateService("1.10.2", new HttpClient(new StubHttpHandler(request =>
            request.RequestUri!.Host.Contains("api.github.com")
                ? JsonResponse(releaseJson)
                : TextResponse("2.0.0"))));
        var result = api.CheckAsync().GetAwaiter().GetResult();
        True(result.Success, "GitHub API: успешный ответ");
        Equal("2.0.0", result.LatestVersion, "GitHub API: tag_name");
        True(result.IsUpdateAvailable, "GitHub API: доступно обновление");
        True(!result.IsLocalNewer, "GitHub API: локальная версия не новее");
        Equal(1, result.Assets.Count, "GitHub API: список файлов релиза");
        Equal("zapret-discord-youtube-2.0.0.zip", result.Assets[0].Name, "GitHub API: имя архива");
        Equal("sha256:d684dd566ff286a4c4fc5615e06455058859f01e98142e2853468a9509ac3d70", result.Assets[0].Digest, "GitHub API: digest архива");
        True(result.ReleaseNotes!.Contains("zapret2"), "GitHub API: текст релиза");
        Equal("2026-12-03", result.PublishedAt?.ToString("yyyy-MM-dd"), "GitHub API: дата публикации");
        Equal("GitHub API", result.Source, "GitHub API: источник");
        True(result.ReleaseUrl!.StartsWith("https://github.com/Flowseal/"), "GitHub API: ссылка на релиз");

        var current = new UpdateService("2.0.0", new HttpClient(new StubHttpHandler(_ => JsonResponse(releaseJson))));
        var noUpdate = current.CheckAsync().GetAwaiter().GetResult();
        True(noUpdate.Success && !noUpdate.IsUpdateAvailable, "Равные версии: обновление не требуется");
        var custom = new UpdateService("2.1.0", new HttpClient(new StubHttpHandler(_ => JsonResponse(releaseJson))));
        var localNewer = custom.CheckAsync().GetAwaiter().GetResult();
        True(localNewer.Success && localNewer.IsLocalNewer && !localNewer.IsUpdateAvailable, "Локальная версия новее релиза");

        var fallback = new UpdateService("1.10.2", new HttpClient(new StubHttpHandler(request =>
            request.RequestUri!.Host.Contains("api.github.com")
                ? new HttpResponseMessage(HttpStatusCode.Forbidden)
                : TextResponse("2.0.1\n"))));
        var fallbackResult = fallback.CheckAsync().GetAwaiter().GetResult();
        True(fallbackResult.Success, "При ошибке API используется version.txt");
        Equal("2.0.1", fallbackResult.LatestVersion, "Резервный источник: версия");
        True(fallbackResult.IsUpdateAvailable, "Резервный источник: обновление найдено");
        True(fallbackResult.Source!.Contains("version.txt"), "Резервный источник помечен");
        True(fallbackResult.ReleaseUrl!.EndsWith("/releases/tag/2.0.1"), "Резервный источник: ссылка на тег");

        var failed = new UpdateService("1.10.2", new HttpClient(new StubHttpHandler(_ => throw new HttpRequestException("сеть недоступна"))));
        var failedResult = failed.CheckAsync().GetAwaiter().GetResult();
        True(!failedResult.Success && !string.IsNullOrWhiteSpace(failedResult.Error), "Ошибка сети возвращается как результат, а не исключение");
    }

    private static void TestResourcePings(string root)
    {
        Console.WriteLine("\n[Пинги ресурсов]");
        Equal(PingQuality.Unreachable, ResourcePingService.Classify(null), "Нет ответа → Unreachable");
        Equal(PingQuality.Excellent, ResourcePingService.Classify(60), "60 мс → Excellent");
        Equal(PingQuality.Good, ResourcePingService.Classify(61), "61 мс → Good");
        Equal(PingQuality.Good, ResourcePingService.Classify(120), "120 мс → Good");
        Equal(PingQuality.High, ResourcePingService.Classify(121), "121 мс → High");
        var actual = new TargetsParser().ParseFile(Path.Combine(root, "utils", "targets.txt"));
        Equal("Discord Main", ResourcePingService.DisplayName(actual.Single(t => t.Key == "DiscordMain")), "Отображаемое имя DiscordMain");
        Equal("Cloudflare DNS 1.1.1.1", ResourcePingService.DisplayName(actual.Single(t => t.Key == "CloudflareDNS1111")), "Отображаемое имя DNS-цели");

        var targets = new List<TestTarget>
        {
            new() { Key = "Fast", RawValue = "https://fast.test", Url = "https://fast.test", Host = "fast.test", Group = "Discord" },
            new() { Key = "Slow", RawValue = "https://slow.test", Url = "https://slow.test", Host = "slow.test", Group = "Discord" },
            new() { Key = "Down", RawValue = "PING:down.test", Host = "down.test", Group = "YouTube" }
        };
        var service = new ResourcePingService((host, _, _) =>
            Task.FromResult<int?>(host == "fast.test" ? 22 : host == "slow.test" ? 145 : null));
        var progress = new SyncProgress<PingProgress>();
        var results = service.CheckAsync(targets, progress: progress).GetAwaiter().GetResult();
        Equal(3, results.Count, "Три результата пинга");
        Equal(22, results.Single(r => r.TargetKey == "Fast").AverageMs, "Fast: 22 мс");
        Equal(145, results.Single(r => r.TargetKey == "Slow").AverageMs, "Slow: 145 мс");
        True(!results.Single(r => r.TargetKey == "Down").Reachable, "Down: нет ответа");
        True(results.All(r => r.ProbesAttempted == 2), "По два замера на цель");
        Equal(22, results.Single(r => r.TargetKey == "Fast").MinMs, "MinMs для Fast");
        Equal(3, progress.Items.Count, "Прогресс по каждой цели");
        True(progress.Items.Any(p => p.Completed == 3 && p.Total == 3), "Итоговый прогресс 3 из 3");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = false;
        try
        {
            new ResourcePingService((_, _, _) => Task.FromResult<int?>(10)).CheckAsync(targets, cancellationToken: cts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        True(cancelled, "Отмена проверки пингов");
    }

    private static int RunLiveUpdateCheck(string root)
    {
        Console.WriteLine("Живая проверка GitHub из .NET HttpClient:");
        var service = new UpdateService(ZapretInstalledVersion.Read(root));
        try
        {
            var result = service.CheckAsync().GetAwaiter().GetResult();
            Console.WriteLine($"Success={result.Success}; installed={result.InstalledVersion}; latest={result.LatestVersion}; update={result.IsUpdateAvailable}; source={result.Source}; error={result.Error}");
            return result.Success ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("EXCEPTION: " + ex);
            return 2;
        }
    }

    private static int RunSettingsSelfTest(string root)
    {
        Console.WriteLine("\n[Сервис-центр: настройки, IPSet, фейки]");
        var temp = CreateTempDirectory(root, "settings-selftest-");
        try
        {
            Directory.CreateDirectory(Path.Combine(temp, "utils"));
            Directory.CreateDirectory(Path.Combine(temp, "lists"));
            Directory.CreateDirectory(Path.Combine(temp, "bin"));
            Equal(GameFilterMode.Disabled, ZapretSettingsStore.LoadGameFilter(temp).Mode, "Game Filter отсутствует → выключен");
            ZapretSettingsStore.SaveGameFilter(temp, GameFilterMode.All, "1024 - 1934, 1936-65535", "5000-5010,6000");
            var gf = ZapretSettingsStore.LoadGameFilter(temp);
            Equal(GameFilterMode.All, gf.Mode, "Game Filter: режим all сохранён");
            Equal("1024-1934,1936-65535", gf.TcpRange, "Game Filter: диапазон TCP сохранён");
            Equal("5000-5010,6000", gf.UdpRange, "Game Filter: диапазон UDP сохранён");
            Equal("5000-5010,6000", gf.EffectiveUdpRange, "Game Filter: UDP применяется в режиме all");
            True(!ZapretSettingsStore.TryNormalizePortRanges("0-10,abc", out _), "Некорректные порты отклонены");
            True(!ZapretSettingsStore.TryNormalizePortRanges("65536", out _), "Порт выше 65535 отклонён");
            ZapretSettingsStore.SaveGameFilter(temp, GameFilterMode.Tcp, "1024-2048", "1024-65535");
            var tcp = ZapretSettingsStore.LoadGameFilter(temp);
            Equal("12", tcp.EffectiveUdpRange, "Game Filter: в режиме TCP UDP получает заглушку 12");
            Equal("1024-2048", tcp.EffectiveTcpRange, "Game Filter: TCP диапазон действует");

            Equal("ws-disorder", ZapretSettingsStore.LoadYoutubeWsMode(temp), "YouTube WS: без файла режим по умолчанию");
            ZapretSettingsStore.SaveYoutubeWsMode(temp, "ws-fake");
            Equal("ws-fake", ZapretSettingsStore.LoadYoutubeWsMode(temp), "YouTube WS: ws-fake сохранён");
            ZapretSettingsStore.SaveYoutubeWsMode(temp, "disabled");
            Equal("disabled", ZapretSettingsStore.LoadYoutubeWsMode(temp), "YouTube WS: disabled сохранён");

            True(!ZapretSettingsStore.IsAutoUpdateEnabled(temp), "Автопроверка по умолчанию выключена");
            ZapretSettingsStore.SetAutoUpdateEnabled(temp, true);
            True(ZapretSettingsStore.IsAutoUpdateEnabled(temp), "Автопроверка включается файлом check_updates.enabled");
            ZapretSettingsStore.SetAutoUpdateEnabled(temp, false);
            True(!ZapretSettingsStore.IsAutoUpdateEnabled(temp), "Автопроверка выключается удалением файла");

            var ipset = Path.Combine(temp, "lists", "ipset-all.txt");
            var backup = ipset + ".backup";
            File.WriteAllText(ipset, string.Concat(Enumerable.Repeat("1.2.3.4/32\r\n", 10)));
            File.Copy(ipset, backup);
            Equal(IpsetFilterStatus.Loaded, ZapretSettingsStore.GetIpsetStatus(temp), "IPSet: полный список → loaded");
            File.WriteAllText(ipset, "203.0.113.113/32\r\n");
            Equal(IpsetFilterStatus.None, ZapretSettingsStore.GetIpsetStatus(temp), "IPSet: заглушка → none");
            File.WriteAllText(ipset, string.Empty);
            Equal(IpsetFilterStatus.Any, ZapretSettingsStore.GetIpsetStatus(temp), "IPSet: пустой файл → any");
            Console.WriteLine("Самопроверка сервис-центра завершена.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL " + ex.Message);
            return 1;
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    private static void TestUpdateInstaller(string root)
    {
        Console.WriteLine("\n[Установщик официальных обновлений]");
        var temp = CreateTempDirectory(root, "installer-");
        try
        {
            var source = Path.Combine(temp, "archive-source");
            var top = Path.Combine(source, "zapret-discord-youtube-9.9.9");
            void Write(string relative, string content)
            {
                var path = Path.Combine(top, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content);
            }

            Write("service.bat", "set \"LOCAL_VERSION=9.9.9\"\r\n");
            Write("bin/winws2.exe", "new-engine");
            Write("general.bat", "NEW general");
            Write("general (ALT).bat", "NEW alt");
            Write("lists/list-general.txt", "new official list");
            Write("lists/list-general-user.txt", "archive must not replace user");
            Write("lists/ipset-all.txt", "203.0.113.113/32\r\n");
            Write("lua/new-engine.lua", "-- new lua");
            Write("utils/targets.txt", "new targets");
            Write("utils/check_updates.enabled", "ENABLED");
            var zipPath = Path.Combine(temp, "release.zip");
            ZipFile.CreateFromDirectory(source, zipPath);
            var bytes = File.ReadAllBytes(zipPath);
            var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var assetUrl = UpdateInstaller.OfficialDownloadPrefix + "9.9.9/zapret-discord-youtube-9.9.9.zip";
            var release = new UpdateCheckResult
            {
                InstalledVersion = "1.0.0",
                LatestVersion = "9.9.9",
                Success = true,
                IsUpdateAvailable = true,
                ReleaseUrl = "https://github.com/Flowseal/zapret-discord-youtube/releases/tag/9.9.9",
                Assets = new[] { new UpdateAsset { Name = "zapret-discord-youtube-9.9.9.zip", DownloadUrl = assetUrl, SizeBytes = bytes.Length, Digest = "sha256:" + sha } }
            };
            var updatesDir = Path.Combine(temp, "updates");
            var installer = new UpdateInstaller(new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) })));
            var downloadProgress = new SyncProgress<UpdateDownloadProgress>();
            var prepared = installer.PrepareAsync(release, updatesDir, downloadProgress).GetAwaiter().GetResult();
            Equal("9.9.9", prepared.Version, "Версия подготовленного обновления");
            Equal(sha, prepared.Sha256, "SHA-256 архива");
            Equal("winws2.exe", Path.GetFileName(Path.Combine(prepared.PayloadRoot, "bin", "winws2.exe")), "В payload найден winws2.exe");
            True(downloadProgress.Items.Any(p => p.Percent >= 100), "Прогресс скачивания дошёл до 100%");
            True(downloadProgress.Items.Any(p => p.Stage.Contains("Распаковываем")), "Есть этап распаковки");
            True(File.Exists(prepared.ArchivePath), "Скачанный архив сохранён");
            Equal(0, Directory.GetFiles(Path.Combine(updatesDir, "9.9.9"), "*.part").Length, "Временный .part удалён после проверки");

            var oldRoot = Path.Combine(temp, "old-root");
            void Old(string relative, string content)
            {
                var path = Path.Combine(oldRoot, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content);
            }

            Old("service.bat", "set \"LOCAL_VERSION=1.0.0\"\r\n");
            Old("bin/winws.exe", "old-engine");
            Old("bin/old-only.bin", "old");
            Old("lua/old.lua", "old lua");
            Old("general.bat", "OLD general");
            Old("general (OLD).bat", "OLD removed strategy");
            Old("lists/list-general.txt", "old official list");
            Old("lists/list-general-user.txt", "MY USER LIST");
            var bigIpSet = string.Concat(Enumerable.Repeat("1.2.3.4/32\r\n", 100));
            Old("lists/ipset-all.txt", bigIpSet);
            Old("utils/game_filter.enabled", "all");
            Old("utils/check_updates.enabled", "ENABLED");
            Old("utils/test results/test_results_2026-12-19_04-21-06.txt", "old report");
            Old("Zapret Control.exe", "GUI BINARY MUST SURVIVE");
            Old("gui-src/keep.txt", "source must survive");

            var installProgress = new SyncProgress<UpdateDownloadProgress>();
            var result = installer.Install(prepared, oldRoot, installProgress);
            Equal("9.9.9", ZapretInstalledVersion.Read(oldRoot), "После установки версия 9.9.9");
            Equal("NEW general", File.ReadAllText(Path.Combine(oldRoot, "general.bat")), "general.bat заменён");
            True(File.Exists(Path.Combine(oldRoot, "general (ALT).bat")), "Новый способ добавлен");
            True(!File.Exists(Path.Combine(oldRoot, "general (OLD).bat")), "Устаревший способ удалён");
            True(File.Exists(Path.Combine(oldRoot, "bin", "winws2.exe")), "winws2.exe установлен");
            True(!File.Exists(Path.Combine(oldRoot, "bin", "winws.exe")), "Старый winws.exe удалён");
            True(!File.Exists(Path.Combine(oldRoot, "bin", "old-only.bin")), "Старые бинарные файлы удалены");
            True(File.Exists(Path.Combine(oldRoot, "lua", "new-engine.lua")), "Lua установлен");
            True(!File.Exists(Path.Combine(oldRoot, "lua", "old.lua")), "Старый lua удалён");
            Equal("MY USER LIST", File.ReadAllText(Path.Combine(oldRoot, "lists", "list-general-user.txt")), "Пользовательский список сохранён");
            Equal(bigIpSet, File.ReadAllText(Path.Combine(oldRoot, "lists", "ipset-all.txt")), "Рабочий ipset-all.txt сохранён");
            Equal("all", File.ReadAllText(Path.Combine(oldRoot, "utils", "game_filter.enabled")), "Игровой фильтр сохранён");
            Equal("GUI BINARY MUST SURVIVE", File.ReadAllText(Path.Combine(oldRoot, "Zapret Control.exe")), "GUI EXE не тронут");
            Equal("source must survive", File.ReadAllText(Path.Combine(oldRoot, "gui-src", "keep.txt")), "Исходники GUI не тронуты");
            True(File.Exists(Path.Combine(oldRoot, "utils", "test results", "archive-before-9.9.9", "test_results_2026-12-19_04-21-06.txt")), "Старый отчёт перенесён в архив");
            Equal(1, result.ReportsArchived, "Счётчик архивных отчётов");
            True(result.PreservedFiles.Contains("lists\\list-general-user.txt"), "Список сохранённых файлов содержит *-user.txt");
            True(result.PreservedFiles.Contains("lists\\ipset-all.txt"), "Список сохранённых файлов содержит ipset-all.txt");
            True(Directory.Exists(result.BackupDirectory), "Резервная копия создана");
            True(File.Exists(Path.Combine(result.BackupDirectory, "general (OLD).bat")), "Удалённый способ есть в резервной копии");
            True(File.Exists(Path.Combine(result.BackupDirectory, "bin", "winws.exe")), "Старый движок есть в резервной копии");
            True(installProgress.Items.Any(p => p.Stage.StartsWith("Устанавливаем файлы")), "Прогресс установки файлов передаётся");
            Console.WriteLine($"  Установлено/обновлено: {result.NewOrUpdatedFiles}, удалено: {result.RemovedOldFiles}, сохранено: {result.PreservedFiles.Count}, отчётов в архиве: {result.ReportsArchived}");

            var badRelease = new UpdateCheckResult
            {
                InstalledVersion = "1.0.0", LatestVersion = "9.9.9", Success = true, IsUpdateAvailable = true,
                Assets = new[] { new UpdateAsset { Name = "zapret-discord-youtube-9.9.9.zip", DownloadUrl = assetUrl, SizeBytes = bytes.Length, Digest = "sha256:" + new string('0', 64) } }
            };
            var badInstaller = new UpdateInstaller(new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) })));
            var badRejected = false;
            try { badInstaller.PrepareAsync(badRelease, Path.Combine(temp, "updates-bad")).GetAwaiter().GetResult(); }
            catch (UpdateInstallException ex) { badRejected = ex.Message.Contains("SHA-256"); }
            True(badRejected, "Неверная SHA-256 отклоняет архив");
            var badDir = Path.Combine(temp, "updates-bad", "9.9.9");
            True(!File.Exists(Path.Combine(badDir, "zapret-discord-youtube-9.9.9.zip")) && Directory.GetFiles(badDir, "*.part").Length == 0, "Отклонённый архив и .part удалены");

            var zipSlipPath = Path.Combine(temp, "zipslip.zip");
            using (var fs = new FileStream(zipSlipPath, FileMode.Create))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("../outside.txt");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("bad");
            }
            var slipBytes = File.ReadAllBytes(zipSlipPath);
            var slipRelease = new UpdateCheckResult
            {
                InstalledVersion = "1.0.0", LatestVersion = "9.9.9", Success = true, IsUpdateAvailable = true,
                Assets = new[] { new UpdateAsset { Name = "slip.zip", DownloadUrl = UpdateInstaller.OfficialDownloadPrefix + "9.9.9/slip.zip", SizeBytes = slipBytes.Length, Digest = "sha256:" + Convert.ToHexString(SHA256.HashData(slipBytes)).ToLowerInvariant() } }
            };
            var slipInstaller = new UpdateInstaller(new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(slipBytes) })));
            var slipRejected = false;
            try { slipInstaller.PrepareAsync(slipRelease, Path.Combine(temp, "updates-slip")).GetAwaiter().GetResult(); }
            catch (UpdateInstallException) { slipRejected = true; }
            True(slipRejected, "Zip Slip (..\\outside.txt) отклонён");
            True(!File.Exists(Path.Combine(temp, "updates-slip", "outside.txt")), "Файл вне папки распаковки не создан");
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage TextResponse(string text) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(text, Encoding.UTF8, "text/plain")
    };

    private static string FindRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            if (File.Exists(Path.Combine(current.FullName, "bin", "winws.exe")) && Directory.Exists(Path.Combine(current.FullName, "lists")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Не найден корень zapret. Передайте его аргументом.");
    }

    private static string CreateTempDirectory(string root, string prefix)
    {
        var baseDir = Path.Combine(root, "gui-src", ".tmp-tests");
        Directory.CreateDirectory(baseDir);
        var dir = Path.Combine(baseDir, prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void True(bool condition, string name)
    {
        if (condition)
        {
            Pass(name);
        }
        else
        {
            Fail(name, "условие ложно");
        }
    }

    private static void Equal<T>(T expected, T actual, string name)
    {
        if (EqualityComparer<T>.Default.Equals(expected, actual))
        {
            Pass(name);
        }
        else
        {
            Fail(name, $"ожидалось «{expected}», получено «{actual}»");
        }
    }

    private static void Pass(string name)
    {
        _passed++;
        Console.WriteLine("  OK  " + name);
    }

    private static void Fail(string name, string detail)
    {
        _failed++;
        Console.WriteLine($"  FAIL {name}: {detail}");
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;

        public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = _handler(request);
            response.RequestMessage ??= request;
            return Task.FromResult(response);
        }
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        public List<T> Items { get; } = new();

        public void Report(T value)
        {
            lock (Items)
            {
                Items.Add(value);
            }
        }
    }
}
