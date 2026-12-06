using System.Globalization;
using OpenDeploy.Core.Yaml;

namespace OpenDeploy.Core.Packages;

/// <summary>
/// Reads and writes package.yaml. The format is the one the PowerShell
/// prototype used, so existing packages keep working. Keys are
/// case-insensitive, list fields accept a single value, and unknown keys
/// are kept so a newer file never loses data when saved by an older version.
/// </summary>
public static class PackageYaml
{
    public const string DefaultHeader = "OpenDeploy package. Edit here or in the OpenDeploy Console.";

    public static PackageDefinition Parse(string yaml)
    {
        var map = YamlTree.LoadMap(yaml);
        return FromMap(map);
    }

    public static string Serialize(PackageDefinition package, string? header = DefaultHeader) =>
        YamlWriter.Write(ToMap(package), header);

    // ------------------------------------------------------------------ read

    private static readonly string[] PackageKeys =
    [
        "Name", "Version", "Description", "Publisher", "Source", "WinGetId", "Architecture", "PreferType",
        "Locale", "VersionCheck", "InstallerType", "Updated", "Options", "Conditions", "Steps",
    ];

    private static PackageDefinition FromMap(YamlMap m) => new()
    {
        Name = m.GetString("Name") ?? string.Empty,
        Version = m.GetString("Version"),
        Description = m.GetString("Description"),
        Publisher = m.GetString("Publisher"),
        Source = m.GetString("Source"),
        WinGetId = m.GetString("WinGetId"),
        Architecture = m.GetString("Architecture"),
        PreferType = m.GetString("PreferType"),
        Locale = m.GetString("Locale"),
        VersionCheck = m.GetBool("VersionCheck"),
        InstallerType = m.GetString("InstallerType"),
        Updated = m.GetString("Updated"),
        Options = OptionsFromMap(m.GetMap("Options")),
        Conditions = m.GetMaps("Conditions").Select(ConditionFromMap).ToList(),
        Steps = m.GetMaps("Steps").Select(StepFromMap).ToList(),
        Extra = Rest(m, PackageKeys),
    };

    private static PackageOptions OptionsFromMap(YamlMap? m) => m is null ? new() : new()
    {
        TimeoutMinutes = m.GetInt("TimeoutMinutes"),
        StepTimeoutMinutes = m.GetInt("StepTimeoutMinutes"),
        Extra = Rest(m, ["TimeoutMinutes", "StepTimeoutMinutes"]),
    };

    private static readonly string[] StepKeys =
    [
        "Name", "Type", "Enabled", "ErrorMode", "TimeoutMinutes", "SuccessCodes", "Managed", "Conditions",
        "File", "Parameters", "Command", "Script", "Source", "Destination", "Application",
        "DelaySeconds", "Seconds", "Text", "Package", "IncludeFolder",
    ];

    private static PackageStep StepFromMap(YamlMap m)
    {
        var type = m.GetString("Type") ?? string.Empty;
        return new PackageStep
        {
            Name = m.GetString("Name") ?? StepTypes.Normalize(type) ?? type,
            Type = StepTypes.Normalize(type) ?? type,
            Enabled = m.GetBool("Enabled") ?? true,
            ErrorMode = string.Equals(m.GetString("ErrorMode"), "Continue", StringComparison.OrdinalIgnoreCase) ? ErrorMode.Continue : ErrorMode.Stop,
            TimeoutMinutes = m.GetInt("TimeoutMinutes"),
            SuccessCodes = m.ContainsKey("SuccessCodes") ? ParseCodes(m.GetStringList("SuccessCodes")) : null,
            Managed = m.GetBool("Managed") ?? false,
            Conditions = m.GetMaps("Conditions").Select(ConditionFromMap).ToList(),
            File = m.GetString("File"),
            Parameters = m.GetString("Parameters"),
            Command = m.GetString("Command"),
            Script = m.GetString("Script"),
            Source = m.GetString("Source"),
            Destination = m.GetString("Destination"),
            Application = m.GetStringList("Application"),
            DelaySeconds = m.GetInt("DelaySeconds"),
            Seconds = m.GetInt("Seconds"),
            Text = m.GetString("Text"),
            Package = m.GetString("Package"),
            IncludeFolder = m.GetBool("IncludeFolder") ?? false,
            Extra = Rest(m, StepKeys),
        };
    }

    private static readonly string[] ConditionKeys =
    [
        "Type", "Value", "MinVersion", "MaxVersion", "ProductType", "NameLike", "State", "Path",
        "ValueName", "Version", "Name", "Script", "Managed", "Release",
    ];

    private static Condition ConditionFromMap(YamlMap m)
    {
        var type = m.GetString("Type") ?? string.Empty;
        var normalized = ConditionTypes.Normalize(type) ?? type;
        var isRegistry = normalized == ConditionTypes.Registry;
        return new Condition
        {
            Type = normalized,
            Value = isRegistry ? [] : m.GetStringList("Value"),
            CompareValue = isRegistry ? m.GetString("Value") : null,
            MinVersion = m.GetString("MinVersion"),
            MaxVersion = m.GetString("MaxVersion"),
            ProductType = m.GetStringList("ProductType"),
            NameLike = m.GetString("NameLike"),
            Release = m.GetStringList("Release"),
            State = m.GetString("State"),
            Path = m.GetString("Path"),
            ValueName = m.GetString("ValueName"),
            Version = m.GetString("Version"),
            Name = m.GetStringList("Name"),
            Script = m.GetString("Script"),
            Managed = m.GetBool("Managed") ?? false,
            Extra = Rest(m, ConditionKeys),
        };
    }

    private static List<long> ParseCodes(IEnumerable<string> values)
    {
        var codes = new List<long>();
        foreach (var v in values)
        {
            if (!long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
            {
                throw new FormatException($"'{v}' is not a valid exit code in SuccessCodes.");
            }
            codes.Add(code);
        }
        return codes;
    }

    private static YamlMap Rest(YamlMap m, string[] known)
    {
        var rest = new YamlMap();
        foreach (var (k, v) in m)
        {
            if (!known.Contains(k, StringComparer.OrdinalIgnoreCase))
            {
                rest[k] = v;
            }
        }
        return rest;
    }

    // ----------------------------------------------------------------- write

    private static List<KeyValuePair<string, object?>> ToMap(PackageDefinition p)
    {
        var m = new List<KeyValuePair<string, object?>>();
        Add(m, "Name", p.Name);
        Add(m, "Version", p.Version);
        Add(m, "Description", p.Description);
        Add(m, "Publisher", p.Publisher);
        Add(m, "Source", p.Source);
        Add(m, "WinGetId", p.WinGetId);
        Add(m, "Architecture", p.Architecture);
        Add(m, "PreferType", p.PreferType);
        Add(m, "Locale", p.Locale);
        Add(m, "VersionCheck", p.VersionCheck);
        Add(m, "InstallerType", p.InstallerType);
        Add(m, "Updated", p.Updated);

        var options = new List<KeyValuePair<string, object?>>();
        Add(options, "TimeoutMinutes", p.Options.TimeoutMinutes);
        Add(options, "StepTimeoutMinutes", p.Options.StepTimeoutMinutes);
        options.AddRange(p.Options.Extra);
        if (options.Count > 0)
        {
            m.Add(new("Options", options));
        }

        m.Add(new("Conditions", p.Conditions.Select(ConditionToMap).ToList()));
        m.Add(new("Steps", p.Steps.Select(StepToMap).ToList()));
        m.AddRange(p.Extra);
        return m;
    }

    private static List<KeyValuePair<string, object?>> StepToMap(PackageStep s)
    {
        var m = new List<KeyValuePair<string, object?>>();
        Add(m, "Name", s.Name);
        Add(m, "Type", s.Type);
        if (!s.Enabled)
        {
            m.Add(new("Enabled", false));
        }
        Add(m, "File", s.File);
        if (s.IncludeFolder)
        {
            m.Add(new("IncludeFolder", true));
        }
        Add(m, "Parameters", s.Parameters);
        Add(m, "Command", s.Command);
        Add(m, "Script", s.Script);
        Add(m, "Source", s.Source);
        Add(m, "Destination", s.Destination);
        if (s.Application.Count == 1)
        {
            m.Add(new("Application", s.Application[0]));
        }
        else if (s.Application.Count > 1)
        {
            m.Add(new("Application", s.Application));
        }
        Add(m, "DelaySeconds", s.DelaySeconds);
        Add(m, "Seconds", s.Seconds);
        Add(m, "Text", s.Text);
        Add(m, "Package", s.Package);
        if (s.SuccessCodes is { Count: > 0 })
        {
            m.Add(new("SuccessCodes", s.SuccessCodes));
        }
        if (s.ErrorMode == ErrorMode.Continue)
        {
            m.Add(new("ErrorMode", "Continue"));
        }
        Add(m, "TimeoutMinutes", s.TimeoutMinutes);
        if (s.Managed)
        {
            m.Add(new("Managed", true));
        }
        if (s.Conditions.Count > 0)
        {
            m.Add(new("Conditions", s.Conditions.Select(ConditionToMap).ToList()));
        }
        m.AddRange(s.Extra);
        return m;
    }

    private static List<KeyValuePair<string, object?>> ConditionToMap(Condition c)
    {
        var m = new List<KeyValuePair<string, object?>>();
        Add(m, "Type", c.Type);
        if (c.Value.Count > 0)
        {
            m.Add(new("Value", c.Value));
        }
        if (c.Name.Count == 1)
        {
            m.Add(new("Name", c.Name[0]));
        }
        else if (c.Name.Count > 1)
        {
            m.Add(new("Name", c.Name));
        }
        Add(m, "Path", c.Path);
        Add(m, "ValueName", c.ValueName);
        if (c.Release.Count > 0)
        {
            m.Add(new("Release", c.Release));
        }
        if (c.ProductType.Count > 0)
        {
            m.Add(new("ProductType", c.ProductType));
        }
        Add(m, "MinVersion", c.MinVersion);
        Add(m, "MaxVersion", c.MaxVersion);
        Add(m, "NameLike", c.NameLike);
        Add(m, "State", c.State);
        Add(m, "Value", c.CompareValue);
        Add(m, "Version", c.Version);
        Add(m, "Script", c.Script);
        if (c.Managed)
        {
            m.Add(new("Managed", true));
        }
        m.AddRange(c.Extra);
        return m;
    }

    private static void Add(List<KeyValuePair<string, object?>> m, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            m.Add(new(key, value));
        }
    }

    private static void Add(List<KeyValuePair<string, object?>> m, string key, int? value)
    {
        if (value is not null)
        {
            m.Add(new(key, value.Value));
        }
    }

    private static void Add(List<KeyValuePair<string, object?>> m, string key, bool? value)
    {
        if (value is not null)
        {
            m.Add(new(key, value.Value));
        }
    }
}
