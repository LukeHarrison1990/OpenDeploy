using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenDeploy.Core.Common;

/// <summary>
/// Compares version strings the forgiving way software versions need: by their
/// runs of digits, so "26.06" equals "26.06.00.0", "1.10" is newer than "1.9",
/// and "3.13.17150.0" compares sensibly with "3.13.16". Missing parts count as 0.
/// </summary>
public sealed partial class VersionComparer : IComparer<string?>
{
    public static readonly VersionComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        var a = Parts(x);
        var b = Parts(y);
        var n = Math.Max(a.Count, b.Count);
        for (var i = 0; i < n; i++)
        {
            var p = i < a.Count ? a[i] : 0;
            var q = i < b.Count ? b[i] : 0;
            if (p != q)
            {
                return p < q ? -1 : 1;
            }
        }
        return 0;
    }

    public static bool IsNewer(string? candidate, string? current) => Instance.Compare(candidate, current) > 0;

    private static List<long> Parts(string? text)
    {
        var parts = new List<long>();
        if (string.IsNullOrEmpty(text))
        {
            return parts;
        }
        foreach (Match m in Digits().Matches(text))
        {
            parts.Add(long.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : long.MaxValue);
        }
        return parts;
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();
}
