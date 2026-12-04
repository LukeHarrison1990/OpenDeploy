using System.Text;
using System.Text.RegularExpressions;

namespace OpenDeploy.Core.Common;

/// <summary>
/// PowerShell-style wildcards (*, ?, [abc]) with backtick escapes, case-insensitive.
/// Package conditions written by the prototype use this syntax, e.g. 'Notepad++ *'.
/// </summary>
public static class Wildcard
{
    public static bool IsMatch(string text, string pattern) => ToRegex(pattern).IsMatch(text);

    /// <summary>Escapes wildcard characters so the text matches only itself.</summary>
    public static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '*' or '?' or '[' or ']' or '`')
            {
                sb.Append('`');
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Removes escape backticks, for showing a pattern to people.</summary>
    public static string Unescape(string pattern)
    {
        var sb = new StringBuilder(pattern.Length);
        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == '`' && i + 1 < pattern.Length)
            {
                i++;
            }
            sb.Append(pattern[i]);
        }
        return sb.ToString();
    }

    public static Regex ToRegex(string pattern)
    {
        var sb = new StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            switch (c)
            {
                case '`' when i + 1 < pattern.Length:
                    sb.Append(Regex.Escape(pattern[++i].ToString()));
                    break;
                case '*':
                    sb.Append(".*");
                    break;
                case '?':
                    sb.Append('.');
                    break;
                case '[':
                    var end = pattern.IndexOf(']', i + 1);
                    if (end > i + 1)
                    {
                        var set = pattern[(i + 1)..end].Replace("\\", "\\\\", StringComparison.Ordinal);
                        sb.Append('[').Append(set).Append(']');
                        i = end;
                    }
                    else
                    {
                        sb.Append(Regex.Escape("["));
                    }
                    break;
                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }
        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    }
}
