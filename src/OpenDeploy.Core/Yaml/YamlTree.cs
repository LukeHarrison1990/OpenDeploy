using System.Globalization;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace OpenDeploy.Core.Yaml;

/// <summary>
/// An unquoted YAML scalar, kept exactly as written. Package files are edited by
/// hand, so "Version: 1.10" must stay "1.10" rather than becoming the number 1.1.
/// </summary>
public sealed record YamlPlain(string Raw)
{
    public override string ToString() => Raw;
}

/// <summary>
/// Loads YAML into a simple tree of <see cref="YamlMap"/>, <see cref="List{T}"/>,
/// <see cref="string"/> (quoted or block text), <see cref="YamlPlain"/> and null.
/// Keys are matched case-insensitively, as the PowerShell prototype did.
/// </summary>
public static class YamlTree
{
    public static YamlMap LoadMap(string text)
    {
        var stream = new YamlStream();
        try
        {
            using var reader = new StringReader(text);
            stream.Load(reader);
        }
        catch (YamlException ex)
        {
            // YamlDotNet's messages are terse; keep them, but add where.
            var message = ex.Message.StartsWith("Duplicate key", StringComparison.Ordinal)
                ? $"A key appears twice ({ex.Message.Replace("Duplicate key ", "'", StringComparison.Ordinal)}')"
                : ex.InnerException?.Message ?? ex.Message;
            throw new FormatException($"{message} at line {ex.Start.Line}, column {ex.Start.Column}.", ex);
        }
        if (stream.Documents.Count == 0)
        {
            throw new FormatException("The file is empty.");
        }
        return Convert(stream.Documents[0].RootNode) as YamlMap
            ?? throw new FormatException("Expected a YAML mapping (key: value pairs) at the top level.");
    }

    private static object? Convert(YamlNode node) => node switch
    {
        YamlMappingNode map => ConvertMap(map),
        YamlSequenceNode seq => seq.Children.Select(Convert).ToList(),
        YamlScalarNode scalar => ConvertScalar(scalar),
        _ => throw new FormatException($"Unsupported YAML node at line {node.Start.Line}."),
    };

    private static YamlMap ConvertMap(YamlMappingNode node)
    {
        var map = new YamlMap();
        foreach (var (key, value) in node.Children)
        {
            var name = (key as YamlScalarNode)?.Value
                ?? throw new FormatException($"Only plain keys are supported (line {key.Start.Line}).");
            if (map.ContainsKey(name))
            {
                throw new FormatException($"The key '{name}' appears twice (line {key.Start.Line}).");
            }
            map[name] = Convert(value);
        }
        return map;
    }

    private static object? ConvertScalar(YamlScalarNode node)
    {
        var value = node.Value ?? string.Empty;
        if (node.Style is ScalarStyle.Plain or ScalarStyle.Any)
        {
            if (value.Length == 0 || value is "~" or "null" or "Null" or "NULL")
            {
                return null;
            }
            return new YamlPlain(value);
        }
        return value;
    }
}

/// <summary>An insertion-ordered, case-insensitive YAML mapping.</summary>
public sealed class YamlMap : OrderedDictionary<string, object?>
{
    public YamlMap() : base(StringComparer.OrdinalIgnoreCase) { }

    public string? GetString(string key) => this.TryGetValue(key, out var v) ? AsString(v) : null;

    public int? GetInt(string key) =>
        GetString(key) is { } s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    public long? GetLong(string key) =>
        GetString(key) is { } s && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    public bool? GetBool(string key) => GetString(key)?.ToLowerInvariant() switch
    {
        "true" or "yes" or "on" => true,
        "false" or "no" or "off" => false,
        _ => null,
    };

    public YamlMap? GetMap(string key) => this.TryGetValue(key, out var v) ? v as YamlMap : null;

    public IReadOnlyList<object?> GetList(string key) => this.TryGetValue(key, out var v) switch
    {
        false => [],
        _ when v is List<object?> list => list,
        _ when v is null => [],
        _ => [v],
    };

    /// <summary>A value written either as one item or as a list of items.</summary>
    public List<string> GetStringList(string key) =>
        GetList(key).Select(AsString).Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToList();

    public IEnumerable<YamlMap> GetMaps(string key) => GetList(key).OfType<YamlMap>();

    public static string? AsString(object? value) => value switch
    {
        null => null,
        string s => s,
        YamlPlain p => p.Raw,
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };
}
