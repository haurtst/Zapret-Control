namespace ZapretControl.App.Services;

public sealed class AppPaths
{
    public required string RootPath { get; init; }
    public required string BinDirectory { get; init; }
    public required string ListsDirectory { get; init; }
    public required string UtilsDirectory { get; init; }
    public required string ResultsDirectory { get; init; }
    public required string TargetsFile { get; init; }
    public required string GameFilterFile { get; init; }
    public required string WinwsExecutable { get; init; }
    public required string DataDirectory { get; init; }
    public required string LogDirectory { get; init; }
    public required string StateFile { get; init; }
    public required string LogFile { get; init; }
    public string UpdatesDirectory => Path.Combine(DataDirectory, "updates");

    public static AppPaths Discover()
    {
        var root = FindRoot();
        var bin = Path.Combine(root, "bin");
        var utils = Path.Combine(root, "utils");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var data = Path.Combine(local, "ZapretControl");
        var logs = Path.Combine(data, "logs");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(logs);
        return new AppPaths
        {
            RootPath = root,
            BinDirectory = bin,
            ListsDirectory = Path.Combine(root, "lists"),
            UtilsDirectory = utils,
            ResultsDirectory = Path.Combine(utils, "test results"),
            TargetsFile = Path.Combine(utils, "targets.txt"),
            GameFilterFile = Path.Combine(utils, "game_filter.enabled"),
            WinwsExecutable = Path.Combine(bin, "winws.exe"),
            DataDirectory = data,
            LogDirectory = logs,
            StateFile = Path.Combine(data, "state.json"),
            LogFile = Path.Combine(logs, "app-" + DateTime.Now.ToString("yyyyMMdd") + ".log")
        };
    }

    private static string FindRoot()
    {
        var starts = new[] { AppContext.BaseDirectory, Path.GetDirectoryName(Environment.ProcessPath) };
        foreach (var start in starts)
        {
            if (string.IsNullOrWhiteSpace(start))
            {
                continue;
            }

            var current = new DirectoryInfo(start);
            for (var depth = 0; current != null && depth < 12; depth++, current = current.Parent)
            {
                if ((File.Exists(Path.Combine(current.FullName, "bin", "winws.exe")) ||
                     File.Exists(Path.Combine(current.FullName, "bin", "winws2.exe"))) &&
                    File.Exists(Path.Combine(current.FullName, "service.bat")))
                {
                    return current.FullName;
                }
            }
        }

        throw new DirectoryNotFoundException(
            "Рядом с Zapret Control не найдена сборка zapret-discord-youtube (bin\\winws.exe и service.bat). " +
            "Положите ZapretControl.exe в корень распакованной сборки.");
    }
}
