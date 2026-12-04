using System.Collections;
using System.Globalization;
using System.Text;

namespace OpenDeploy.Core.Yaml;

/// <summary>
/// Writes package files. Every string is single-quoted, so versions such as
/// '1.10' or '26.06' can never be read back as numbers, and multi-line text
/// (scripts, commands) is written as a literal block that keeps its indentation.
/// </summary>
public static class YamlWriter
{
    public static string Write(IEnumerable<KeyValuePair<string, object?>> map, string? header = null)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(header))
        {
            foreach (var line in header.TrimEnd().Split('\n'))
            {
                sb.Append("# ").Append(line.TrimEnd('\r')).Append('\n');
            }
            sb.Append('\n');
        }
        WriteMap(sb, map, 0);
        return sb.ToString();
    }

    private static void WriteMap(StringBuilder sb, IEnumerable<KeyValuePair<string, object?>> map, int indent)
    {
        var pad = new string(' ', indent);
        foreach (var (key, value) in map)
        {
            if (value is null)
            {
                continue;
            }
            sb.Append(pad).Append(key).Append(':');
            WriteValue(sb, value, indent);
        }
    }

    /// <summary>Writes what follows "key:" (or "- "), including the line break.</summary>
    private static void WriteValue(StringBuilder sb, object value, int indent)
    {
        switch (value)
        {
            case IEnumerable<KeyValuePair<string, object?>> m:
                var entries = m.Where(e => e.Value is not null).ToList();
                if (entries.Count == 0)
                {
                    sb.Append(" {}\n");
                }
                else
                {
                    sb.Append('\n');
                    WriteMap(sb, entries, indent + 2);
                }
                break;

            case string s when s.Contains('\n'):
                WriteBlock(sb, s, indent);
                break;

            case IEnumerable list when value is not string:
                var items = list.Cast<object?>().Where(i => i is not null).ToList();
                if (items.Count == 0)
                {
                    sb.Append(" []\n");
                }
                else if (items.All(IsInlineScalar))
                {
                    sb.Append(" [").Append(string.Join(", ", items.Select(i => Scalar(i!)))).Append("]\n");
                }
                else
                {
                    sb.Append('\n');
                    WriteList(sb, items!, indent + 2);
                }
                break;

            default:
                sb.Append(' ').Append(Scalar(value)).Append('\n');
                break;
        }
    }

    private static void WriteList(StringBuilder sb, List<object> items, int indent)
    {
        var pad = new string(' ', indent);
        foreach (var item in items)
        {
            if (item is IEnumerable<KeyValuePair<string, object?>> map)
            {
                // First key on the "- " line, the rest indented under it.
                var inner = new StringBuilder();
                WriteMap(inner, map, indent + 2);
                var text = inner.ToString();
                if (text.Length == 0)
                {
                    sb.Append(pad).Append("- {}\n");
                    continue;
                }
                sb.Append(pad).Append("- ").Append(text.AsSpan(indent + 2));
            }
            else if (item is string s && s.Contains('\n'))
            {
                sb.Append(pad).Append('-');
                WriteBlock(sb, s, indent);
            }
            else if (item is IEnumerable nested && item is not string)
            {
                sb.Append(pad).Append('-');
                WriteValue(sb, nested, indent);
            }
            else
            {
                sb.Append(pad).Append("- ").Append(Scalar(item)).Append('\n');
            }
        }
    }

    private static void WriteBlock(StringBuilder sb, string text, int indent)
    {
        // "|2-": literal block, content indented two spaces past the key, no trailing newline added.
        sb.Append(" |2-\n");
        var pad = new string(' ', indent + 2);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
        foreach (var line in lines)
        {
            if (line.Length == 0)
            {
                sb.Append('\n');
            }
            else
            {
                sb.Append(pad).Append(line).Append('\n');
            }
        }
    }

    private static bool IsInlineScalar(object? item) =>
        item is not null and not IEnumerable<KeyValuePair<string, object?>> &&
        (item is string s ? !s.Contains('\n') : item is not IEnumerable);

    private static string Scalar(object value) => value switch
    {
        YamlPlain p => p.Raw,
        bool b => b ? "true" : "false",
        int or long or short or byte or uint or ulong or double or float or decimal =>
            ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture),
        _ => "'" + (value.ToString() ?? string.Empty).Replace("'", "''", StringComparison.Ordinal) + "'",
    };
}
