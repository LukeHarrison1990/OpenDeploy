using System.Globalization;

namespace OpenDeploy.Agent;

/// <summary>Version comparison by runs of digits ("26.06" equals "26.06.00.0"). Same rules as OpenDeploy.Core.</summary>
internal static class VersionText
{
    public static int Compare(string? a, string? b)
    {
        var x = Parts(a);
        var y = Parts(b);
        for (var i = 0; i < Math.Max(x.Count, y.Count); i++)
        {
            var p = i < x.Count ? x[i] : 0;
            var q = i < y.Count ? y[i] : 0;
            if (p != q)
            {
                return p < q ? -1 : 1;
            }
        }
        return 0;
    }

    private static List<long> Parts(string? text)
    {
        var parts = new List<long>();
        if (text is null)
        {
            return parts;
        }
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var digit = i < text.Length && char.IsAsciiDigit(text[i]);
            if (digit && start < 0)
            {
                start = i;
            }
            else if (!digit && start >= 0)
            {
                parts.Add(long.TryParse(text.AsSpan(start, i - start), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : long.MaxValue);
                start = -1;
            }
        }
        return parts;
    }
}

/// <summary>PowerShell-style wildcards with backtick escapes, case-insensitive. Same rules as OpenDeploy.Core.</summary>
internal static class WildcardText
{
    public static bool IsMatch(string text, string pattern) => Match(text, 0, pattern, 0);

    private static bool Match(string s, int si, string p, int pi)
    {
        while (pi < p.Length)
        {
            var c = p[pi];
            if (c == '*')
            {
                for (var k = s.Length; k >= si; k--)
                {
                    if (Match(s, k, p, pi + 1))
                    {
                        return true;
                    }
                }
                return false;
            }
            if (si >= s.Length)
            {
                return false;
            }
            if (c == '?')
            {
                si++;
                pi++;
                continue;
            }
            if (c == '[')
            {
                var end = p.IndexOf(']', pi + 1);
                if (end > pi + 1)
                {
                    var set = p.AsSpan(pi + 1, end - pi - 1);
                    if (!InSet(char.ToUpperInvariant(s[si]), set))
                    {
                        return false;
                    }
                    si++;
                    pi = end + 1;
                    continue;
                }
            }
            if (c == '`' && pi + 1 < p.Length)
            {
                c = p[++pi];
            }
            if (char.ToUpperInvariant(c) != char.ToUpperInvariant(s[si]))
            {
                return false;
            }
            si++;
            pi++;
        }
        return si == s.Length;
    }

    private static bool InSet(char c, ReadOnlySpan<char> set)
    {
        for (var i = 0; i < set.Length; i++)
        {
            if (i + 2 < set.Length && set[i + 1] == '-')
            {
                if (c >= char.ToUpperInvariant(set[i]) && c <= char.ToUpperInvariant(set[i + 2]))
                {
                    return true;
                }
                i += 2;
            }
            else if (char.ToUpperInvariant(set[i]) == c)
            {
                return true;
            }
        }
        return false;
    }
}
