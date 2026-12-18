using System.Windows.Media;
using ZapretControl.Core;

namespace ZapretControl.App.ViewModels;

public static class UiPalette
{
    private static readonly Dictionary<string, SolidColorBrush> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static SolidColorBrush Brush(string hex)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(hex, out var cached))
            {
                return cached;
            }

            var color = (Color)ColorConverter.ConvertFromString(hex);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            Cache[hex] = brush;
            return brush;
        }
    }

    public static SolidColorBrush StatusForeground(StrategyHealth health)
    {
        return health switch
        {
            StrategyHealth.Works => Brush("#68F0B4"),
            StrategyHealth.AlmostWorks => Brush("#7DDCFF"),
            StrategyHealth.Unstable => Brush("#FFC66D"),
            StrategyHealth.NotWorking => Brush("#FF8D99"),
            StrategyHealth.LaunchFailed => Brush("#FF8D99"),
            _ => Brush("#A6B4CC")
        };
    }

    public static SolidColorBrush StatusBackground(StrategyHealth health)
    {
        return health switch
        {
            StrategyHealth.Works => Brush("#173D32"),
            StrategyHealth.AlmostWorks => Brush("#16394A"),
            StrategyHealth.Unstable => Brush("#3D3018"),
            StrategyHealth.NotWorking => Brush("#3F2029"),
            StrategyHealth.LaunchFailed => Brush("#3F2029"),
            _ => Brush("#1B2A40")
        };
    }

    public static int HealthOrder(StrategyHealth health)
    {
        return health switch
        {
            StrategyHealth.Works => 0,
            StrategyHealth.AlmostWorks => 1,
            StrategyHealth.Unstable => 2,
            StrategyHealth.NotWorking => 3,
            StrategyHealth.LaunchFailed => 4,
            _ => 5
        };
    }

    public static string Plural(int count, string one, string few, string many)
    {
        var mod10 = Math.Abs(count) % 10;
        var mod100 = Math.Abs(count) % 100;
        if (mod10 == 1 && mod100 != 11)
        {
            return one;
        }

        if (mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14)
        {
            return few;
        }

        return many;
    }
}
