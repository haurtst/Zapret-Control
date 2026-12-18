using System.Text.RegularExpressions;

namespace ZapretControl.Core;

/// <summary>Сортировка как в service.bat: числа сравниваются как числа (ALT2 раньше ALT10).</summary>
public sealed class NaturalStringComparer : IComparer<string>
{
    public static readonly NaturalStringComparer Instance = new();
    private static readonly Regex NumberRegex = new(@"\d+", RegexOptions.Compiled);

    public static string SortKey(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return NumberRegex.Replace(value, m => m.Value.PadLeft(10, '0'));
    }

    public int Compare(string? x, string? y)
    {
        return StringComparer.OrdinalIgnoreCase.Compare(SortKey(x), SortKey(y));
    }
}
