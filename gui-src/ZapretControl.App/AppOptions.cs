namespace ZapretControl.App;

public sealed class AppOptions
{
    public bool NoElevate { get; private set; }
    public bool PreviewAdmin { get; private set; }
    public bool PreviewDisconnected { get; private set; }
    public bool PreviewPings { get; private set; }
    public string? PreviewUpdateVersion { get; private set; }
    public bool ReplaceInstance { get; private set; }
    public bool ShowExistingOnly { get; private set; }
    public string? ScreenshotPath { get; private set; }
    public string ScreenshotPage { get; private set; } = "home";
    public double Width { get; private set; } = 1400;
    public double Height { get; private set; } = 900;

    public static AppOptions Parse(string[] args)
    {
        var options = new AppOptions();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--no-elevate":
                    options.NoElevate = true;
                    break;
                case "--preview-admin":
                    options.PreviewAdmin = true;
                    break;
                case "--preview-disconnected":
                    options.PreviewDisconnected = true;
                    break;
                case "--preview-pings":
                    options.PreviewPings = true;
                    break;
                case "--preview-update":
                    if (i + 1 < args.Length)
                    {
                        options.PreviewUpdateVersion = args[++i];
                    }

                    break;
                case "--replace":
                    options.ReplaceInstance = true;
                    break;
                case "--show-existing":
                    options.ShowExistingOnly = true;
                    break;
                case "--screenshot":
                    if (i + 1 < args.Length)
                    {
                        options.ScreenshotPath = Path.GetFullPath(args[++i]);
                        options.NoElevate = true;
                    }

                    break;
                case "--page":
                    if (i + 1 < args.Length)
                    {
                        options.ScreenshotPage = args[++i].ToLowerInvariant();
                    }

                    break;
                case "--width":
                    if (i + 1 < args.Length && double.TryParse(args[++i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var width))
                    {
                        options.Width = width;
                    }

                    break;
                case "--height":
                    if (i + 1 < args.Length && double.TryParse(args[++i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var height))
                    {
                        options.Height = height;
                    }

                    break;
            }
        }

        return options;
    }
}
