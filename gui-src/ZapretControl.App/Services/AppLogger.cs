using System.Text;
using System.Text.Json;

namespace ZapretControl.App.Services;

public sealed class AppLogger
{
    private readonly string _logPath;
    private readonly object _gate = new();

    public AppLogger(string logPath)
    {
        _logPath = logPath;
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
    }

    public event Action<string>? LineAdded;
    public string LogFilePath => _logPath;

    public void Info(string message) => Write("INFO", message);
    public void Ok(string message) => Write("OK", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message) => Write("ERR", message);
    public void Process(string message) => Write("WINWS", message);

    public void StartupHeader(string text)
    {
        WriteRaw("------ " + text + " ------");
    }

    private void Write(string tag, string message)
    {
        foreach (var line in (message ?? string.Empty).Replace("\r\n", "\n").Split('\n'))
        {
            WriteRaw($"[{DateTime.Now:HH:mm:ss}] {tag,-5} {line.TrimEnd()}");
        }
    }

    private void WriteRaw(string line)
    {
        lock (_gate)
        {
            try
            {
                File.AppendAllText(_logPath, line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            try
            {
                LineAdded?.Invoke(line);
            }
            catch
            {
            }
        }
    }
}

public sealed class AppState
{
    public string? SelectedStrategyFileName { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public string? LastNotifiedUpdateVersion { get; set; }
}

public static class AppStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppState Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                return JsonSerializer.Deserialize<AppState>(File.ReadAllText(path), JsonOptions) ?? new AppState();
            }
        }
        catch
        {
        }

        return new AppState();
    }

    public static void Save(string path, AppState state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(state, JsonOptions), new UTF8Encoding(false));
        }
        catch
        {
        }
    }
}
