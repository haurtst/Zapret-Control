using System.Drawing;
using System.Windows.Forms;

namespace ZapretControl.App.Services;

/// <summary>Значок приложения в системной области уведомлений и его контекстное меню.</summary>
public sealed class TrayIconManager : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _statusItem;
    private readonly Icon _icon;
    private bool _disposed;

    public TrayIconManager()
    {
        _icon = LoadIcon();
        _menu = new ContextMenuStrip
        {
            BackColor = Color.FromArgb(16, 27, 47),
            ForeColor = Color.FromArgb(226, 236, 250),
            ShowImageMargin = false,
            ShowCheckMargin = false,
            Padding = new Padding(4, 5, 4, 5),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point),
            Renderer = new ToolStripProfessionalRenderer(new TrayColorTable()) { RoundedEdges = true }
        };

        _statusItem = new ToolStripMenuItem("Не подключено") { Enabled = false };
        var openItem = new ToolStripMenuItem("Открыть Zapret Control")
        {
            Font = new Font(_menu.Font, FontStyle.Bold)
        };
        openItem.Click += (_, _) => OpenRequested?.Invoke();
        var checkItem = new ToolStripMenuItem("Проверить обновления");
        checkItem.Click += (_, _) => CheckUpdatesRequested?.Invoke();
        var exitItem = new ToolStripMenuItem("Выход");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _menu.Items.Add(_statusItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(openItem);
        _menu.Items.Add(checkItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Text = "Zapret Control",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.MouseClick += (_, args) =>
        {
            if (args.Button == MouseButtons.Left)
            {
                OpenRequested?.Invoke();
            }
        };
    }

    public event Action? OpenRequested;
    public event Action? CheckUpdatesRequested;
    public event Action? ExitRequested;

    public void UpdateState(string statusText, string tooltip)
    {
        if (_disposed)
        {
            return;
        }

        _statusItem.Text = statusText;
        var text = string.IsNullOrWhiteSpace(tooltip) ? "Zapret Control" : tooltip;
        _notifyIcon.Text = text.Length <= 63 ? text : text[..63];
    }

    public void ShowBalloon(string title, string text, bool warning = false)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _notifyIcon.ShowBalloonTip(
                5500,
                title,
                text,
                warning ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
            _icon.Dispose();
        }
        catch
        {
        }
    }

    private static Icon LoadIcon()
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (resource != null)
            {
                using var stream = resource.Stream;
                return new Icon(stream, new Size(32, 32));
            }
        }
        catch
        {
        }

        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(path))
            {
                var icon = Icon.ExtractAssociatedIcon(path);
                if (icon != null)
                {
                    return icon;
                }
            }
        }
        catch
        {
        }

        return SystemIcons.Application;
    }

    private sealed class TrayColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Color.FromArgb(16, 27, 47);
        public override Color ImageMarginGradientBegin => Color.FromArgb(16, 27, 47);
        public override Color ImageMarginGradientMiddle => Color.FromArgb(16, 27, 47);
        public override Color ImageMarginGradientEnd => Color.FromArgb(16, 27, 47);
        public override Color MenuBorder => Color.FromArgb(43, 69, 104);
        public override Color MenuItemBorder => Color.FromArgb(63, 174, 131);
        public override Color MenuItemSelected => Color.FromArgb(30, 51, 80);
        public override Color MenuItemSelectedGradientBegin => Color.FromArgb(30, 51, 80);
        public override Color MenuItemSelectedGradientEnd => Color.FromArgb(30, 51, 80);
        public override Color MenuItemPressedGradientBegin => Color.FromArgb(25, 44, 70);
        public override Color MenuItemPressedGradientEnd => Color.FromArgb(25, 44, 70);
        public override Color SeparatorDark => Color.FromArgb(35, 52, 79);
        public override Color SeparatorLight => Color.FromArgb(35, 52, 79);
    }
}
