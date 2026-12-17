namespace OpenDeploy.Protocol;

public static class CollectionKinds
{
    /// <summary>Members are worked out from rules, every time.</summary>
    public const string Dynamic = "Dynamic";

    /// <summary>Members are chosen by hand.</summary>
    public const string Static = "Static";

    /// <summary>Holds other collections; has no members of its own.</summary>
    public const string Folder = "Folder";
}

/// <summary>
/// A named set of computers: from rules (dynamic), picked by hand (static), or a folder of
/// other collections. Deployments can target a collection, so it can be a moving target such as
/// "computers with Chrome older than the package's version".
/// </summary>
public sealed class CollectionDefinition
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>The folder it's in (a collection ID), or null at the top.</summary>
    public string? Parent { get; set; }

    public string Kind { get; set; } = CollectionKinds.Dynamic;

    /// <summary>Dynamic: All (every rule must match) or Any (one is enough).</summary>
    public string Match { get; set; } = RuleMatch.All;

    public List<CollectionRule> Rules { get; set; } = [];

    /// <summary>Static: the computers in it.</summary>
    public List<string> Computers { get; set; } = [];

    /// <summary>Made by OpenDeploy (can't be changed or deleted).</summary>
    public bool BuiltIn { get; set; }

    /// <summary>For an "outdated" collection: the package that would update its computers.</summary>
    public string? Package { get; set; }
}

public static class RuleMatch
{
    public const string All = "All";
    public const string Any = "Any";
}

/// <summary>
/// One test of a computer: a field, an operator and a value; or a group of rules with its own
/// All/Any. For Application rules, Value is the program's name (wildcards allowed) and
/// VersionOperator/Version optionally narrow it to some versions.
/// </summary>
public sealed class CollectionRule
{
    public string Field { get; set; } = string.Empty;
    public string Operator { get; set; } = string.Empty;
    public string? Value { get; set; }
    public string? VersionOperator { get; set; }
    public string? Version { get; set; }

    /// <summary>For a group (Field "Group"): All or Any.</summary>
    public string? Match { get; set; }

    public List<CollectionRule>? Rules { get; set; }

    public const string GroupField = "Group";

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsGroup => Field.Equals(GroupField, StringComparison.OrdinalIgnoreCase);
}

/// <summary>How the server keeps the inventory up to date. Stored in the inventory database.</summary>
public sealed class InventorySettings
{
    /// <summary>How often to check which computers are online (0: never).</summary>
    public int HeartbeatMinutes { get; set; } = 10;

    /// <summary>Scan each computer when its last scan is older than this (0: only when asked).</summary>
    public int ScanEveryHours { get; set; } = 24;

    /// <summary>Scan a computer as soon as it comes back online, if its scan is due.</summary>
    public bool ScanWhenOnline { get; set; } = true;

    /// <summary>How many computers to scan at once.</summary>
    public int ThrottleLimit { get; set; } = 8;

    public int ScanTimeoutMinutes { get; set; } = 10;

    /// <summary>How long to keep the history of changes.</summary>
    public int KeepChangesDays { get; set; } = 365;

    /// <summary>The built-in scanners to run. Empty: all of them.</summary>
    public List<string> Scanners { get; set; } = [];

    public List<CustomScanner> CustomScanners { get; set; } = [];

    /// <summary>Where in Active Directory to find computers to add.</summary>
    public List<DirectorySync> ActiveDirectory { get; set; } = [];

    /// <summary>How often to look in Active Directory for new computers (0: only when asked).</summary>
    public int SyncEveryHours { get; set; } = 4;
}

/// <summary>A part of Active Directory whose computers are added to the inventory.</summary>
public sealed class DirectorySync
{
    /// <summary>An OU or container (distinguished name). Empty with no group or filter: the whole domain.</summary>
    public string? SearchBase { get; set; }

    /// <summary>A group whose computer members to add.</summary>
    public string? Group { get; set; }

    /// <summary>An LDAP filter, e.g. (operatingSystem=*Server*).</summary>
    public string? Filter { get; set; }

    public bool IncludeDisabled { get; set; }

    /// <summary>Remove computers this source added when they're no longer in Active Directory.</summary>
    public bool RemoveMissing { get; set; }

    public string Describe() =>
        Group is { Length: > 0 } g ? $"group {g}"
        : SearchBase is { Length: > 0 } b ? (Filter is { Length: > 0 } f ? $"{b} where {f}" : b)
        : Filter is { Length: > 0 } f2 ? f2
        : "the whole domain";
}
