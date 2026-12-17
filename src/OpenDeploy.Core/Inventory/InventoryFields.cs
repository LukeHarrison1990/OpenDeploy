using OpenDeploy.Protocol;

namespace OpenDeploy.Core.Inventory;

/// <summary>What kind of value a field holds, which decides the operators it offers.</summary>
public static class FieldTypes
{
    public const string Text = "Text";

    /// <summary>Several text values (e.g. IP addresses): matches if any of them does.</summary>
    public const string List = "List";

    public const string Number = "Number";
    public const string Version = "Version";
    public const string Date = "Date";
    public const string Bool = "Bool";
    public const string Application = "Application";
    public const string Hotfix = "Hotfix";
    public const string Collection = "Collection";
}

public static class Operators
{
    public const string Is = "Equals";
    public const string NotEquals = "NotEquals";
    public const string Contains = "Contains";
    public const string NotContains = "NotContains";
    public const string StartsWith = "StartsWith";
    public const string EndsWith = "EndsWith";
    public const string Like = "Like";
    public const string NotLike = "NotLike";
    public const string IsEmpty = "IsEmpty";
    public const string IsNotEmpty = "IsNotEmpty";
    public const string LessThan = "LessThan";
    public const string AtMost = "AtMost";
    public const string GreaterThan = "GreaterThan";
    public const string AtLeast = "AtLeast";
    public const string OlderThanDays = "OlderThanDays";
    public const string WithinDays = "WithinDays";
    public const string Before = "Before";
    public const string After = "After";
    public const string IsTrue = "IsTrue";
    public const string IsFalse = "IsFalse";
    public const string Installed = "Installed";
    public const string NotInstalled = "NotInstalled";
    public const string InCollection = "InCollection";
    public const string NotInCollection = "NotInCollection";

    /// <summary>How each operator reads in the rule editor.</summary>
    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [Is] = "is",
        [NotEquals] = "is not",
        [Contains] = "contains",
        [NotContains] = "doesn't contain",
        [StartsWith] = "starts with",
        [EndsWith] = "ends with",
        [Like] = "matches (wildcards)",
        [NotLike] = "doesn't match (wildcards)",
        [IsEmpty] = "is unknown",
        [IsNotEmpty] = "is known",
        [LessThan] = "is less than",
        [AtMost] = "is at most",
        [GreaterThan] = "is more than",
        [AtLeast] = "is at least",
        [OlderThanDays] = "is more than N days ago",
        [WithinDays] = "is within the last N days",
        [Before] = "is before",
        [After] = "is after",
        [IsTrue] = "is yes",
        [IsFalse] = "is no",
        [Installed] = "is installed",
        [NotInstalled] = "is not installed",
        [InCollection] = "is in",
        [NotInCollection] = "is not in",
    };

    /// <summary>The operators each type of field offers, most useful first.</summary>
    public static IReadOnlyList<string> For(string fieldType) => fieldType switch
    {
        FieldTypes.Text => [Is, NotEquals, Contains, NotContains, StartsWith, EndsWith, Like, NotLike, IsEmpty, IsNotEmpty],
        FieldTypes.List => [Is, NotEquals, Contains, NotContains, StartsWith, Like, NotLike, IsEmpty, IsNotEmpty],
        FieldTypes.Number or FieldTypes.Version => [Is, NotEquals, LessThan, AtMost, GreaterThan, AtLeast, IsEmpty, IsNotEmpty],
        FieldTypes.Date => [OlderThanDays, WithinDays, Before, After, IsEmpty, IsNotEmpty],
        FieldTypes.Bool => [IsTrue, IsFalse, IsEmpty],
        FieldTypes.Application or FieldTypes.Hotfix => [Installed, NotInstalled],
        FieldTypes.Collection => [InCollection, NotInCollection],
        _ => [],
    };

    /// <summary>Operators that need no value.</summary>
    public static bool TakesNoValue(string op) =>
        op.Equals(IsEmpty, StringComparison.OrdinalIgnoreCase) || op.Equals(IsNotEmpty, StringComparison.OrdinalIgnoreCase) ||
        op.Equals(IsTrue, StringComparison.OrdinalIgnoreCase) || op.Equals(IsFalse, StringComparison.OrdinalIgnoreCase);

    /// <summary>The operators an Application rule can narrow its versions with.</summary>
    public static readonly IReadOnlyList<string> VersionOperators = [Is, NotEquals, LessThan, AtMost, GreaterThan, AtLeast];
}

/// <summary>A computer as rules see it: its record and, when it has been scanned, its facts and programs.</summary>
public sealed class RuleSubject
{
    public required ComputerRecord Computer { get; init; }
    public IReadOnlyList<InstalledProgram> Software { get; init; } = [];
    public IReadOnlySet<string> Hotfixes { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public ComputerFacts? Facts => Computer.Facts;

    /// <summary>The packages that would update programs on it (see <see cref="OutdatedSoftware"/>). Set by the evaluator.</summary>
    public IReadOnlyList<string> OutdatedPackages { get; internal set; } = [];
}

/// <summary>A program on a computer, as rules and searches see it.</summary>
public sealed record InstalledProgram(string Name, string? Version, string? Publisher, string? User);

/// <summary>A field rules can test, with how to read it from a computer.</summary>
/// <param name="Unit">Shown after the value, e.g. GB.</param>
public sealed record InventoryField(string Name, string Label, string Category, string Type, Func<RuleSubject, object?> Read, string? Unit = null);

/// <summary>Every field collection rules can test.</summary>
public static class InventoryFields
{
    public const string Group = CollectionRule.GroupField;
    public const string Application = "Application";
    public const string Hotfix = "Hotfix";
    public const string Collection = "Collection";
    public const string OutdatedPackage = "OutdatedPackage";

    private const double Gb = 1024.0 * 1024 * 1024;

    public static readonly IReadOnlyList<InventoryField> All =
    [
        new("Name", "Computer name", "Computer", FieldTypes.Text, s => s.Computer.Name),
        new("Online", "Online", "Computer", FieldTypes.Bool, s => s.Computer.Online),
        new("LastSeen", "Last seen online", "Computer", FieldTypes.Date, s => s.Computer.LastSeen),
        new("LastScan", "Last scanned", "Computer", FieldTypes.Date, s => s.Computer.LastScan),
        new("ScanStatus", "Last scan result", "Computer", FieldTypes.Text, s => s.Computer.ScanStatus),
        new("Added", "Added to the inventory", "Computer", FieldTypes.Date, s => s.Computer.Added),
        new("Source", "Added from", "Computer", FieldTypes.Text, s => s.Computer.Source),
        new("Domain", "Domain or workgroup", "Computer", FieldTypes.Text, s => s.Facts?.Domain),
        new("LoggedOnUser", "Signed-in user", "Computer", FieldTypes.Text, s => s.Facts?.LoggedOnUser),
        new("Users", "User with a profile", "Computer", FieldTypes.List, s => s.Facts?.Users),
        new("LastBoot", "Last started", "Computer", FieldTypes.Date, s => s.Facts?.LastBoot),
        new("RestartPending", "Restart pending", "Computer", FieldTypes.Bool, s => s.Facts?.RestartPending),

        new("WindowsRelease", "Windows release", "Operating system", FieldTypes.Text, s => WindowsRelease(s.Facts)),
        new("OsName", "Windows name", "Operating system", FieldTypes.Text, s => s.Facts?.OsName),
        new("OsRelease", "Feature update", "Operating system", FieldTypes.Text, s => s.Facts?.OsRelease),
        new("OsVersion", "Windows version", "Operating system", FieldTypes.Version, s => s.Facts?.OsVersion),
        new("OsBuild", "Windows build", "Operating system", FieldTypes.Number, s => s.Facts?.OsBuild),
        new("ProductType", "Workstation or server", "Operating system", FieldTypes.Text, s => s.Facts?.ProductType),
        new("Edition", "Windows edition", "Operating system", FieldTypes.Text, s => s.Facts?.Edition),
        new("OsInstalled", "Windows installed", "Operating system", FieldTypes.Date, s => s.Facts?.OsInstalled),

        new("Manufacturer", "Manufacturer", "Hardware", FieldTypes.Text, s => s.Facts?.Manufacturer),
        new("Model", "Model", "Hardware", FieldTypes.Text, s => s.Facts?.Model),
        new("SerialNumber", "Serial number", "Hardware", FieldTypes.Text, s => s.Facts?.SerialNumber),
        new("Chassis", "Type (laptop, desktop...)", "Hardware", FieldTypes.Text, s => s.Facts?.Chassis),
        new("Processor", "Processor", "Hardware", FieldTypes.Text, s => s.Facts?.Processor),
        new("Cores", "Processor cores", "Hardware", FieldTypes.Number, s => s.Facts?.Cores),
        new("Memory", "Memory", "Hardware", FieldTypes.Number, s => s.Facts?.MemoryBytes is { } m ? Math.Round(m / Gb, 1) : null, "GB"),
        new("Architecture", "Architecture", "Hardware", FieldTypes.Text, s => s.Facts?.Architecture),
        new("BiosVersion", "BIOS version", "Hardware", FieldTypes.Text, s => s.Facts?.BiosVersion),
        new("SystemDriveFree", "Free space on the Windows drive", "Hardware", FieldTypes.Number,
            s => s.Facts?.SystemDriveFree is { } f ? Math.Round(f / Gb, 1) : null, "GB"),
        new("SystemDriveSize", "Size of the Windows drive", "Hardware", FieldTypes.Number,
            s => s.Facts?.SystemDriveSize is { } f ? Math.Round(f / Gb, 1) : null, "GB"),
        new("LowestFreePercent", "Free space on the fullest drive", "Hardware", FieldTypes.Number, s => s.Facts?.LowestFreePercent, "%"),

        new("IpAddress", "IP address", "Network", FieldTypes.List, s => s.Facts?.IpAddresses),
        new("MacAddress", "MAC address", "Network", FieldTypes.List, s => s.Facts?.MacAddresses),

        new("BitLocker", "BitLocker on the Windows drive", "Security", FieldTypes.Text, s => s.Facts?.SystemDriveBitLocker),
        new("TpmPresent", "Has a TPM", "Security", FieldTypes.Bool, s => s.Facts?.TpmPresent),
        new("TpmVersion", "TPM version", "Security", FieldTypes.Version, s => s.Facts?.TpmVersion),
        new("SecureBoot", "Secure Boot on", "Security", FieldTypes.Bool, s => s.Facts?.SecureBoot),
        new("Antivirus", "Antivirus", "Security", FieldTypes.Text, s => s.Facts?.Antivirus),
        new("AntivirusOn", "Antivirus on", "Security", FieldTypes.Bool, s => s.Facts?.AntivirusOn),
        new("AntivirusUpdated", "Antivirus definitions updated", "Security", FieldTypes.Date, s => s.Facts?.AntivirusUpdated),
        new("FirewallOn", "Firewall on", "Security", FieldTypes.Bool, s => s.Facts?.FirewallOn),
        new("LocalAdministrator", "Local administrator", "Security", FieldTypes.List, s => s.Facts?.LocalAdministrators),

        new(Application, "Program", "Software and updates", FieldTypes.Application, s => null),
        new(Hotfix, "Windows update (KB)", "Software and updates", FieldTypes.Hotfix, s => null),
        new(OutdatedPackage, "Out of date (package that updates it)", "Software and updates", FieldTypes.List, s => s.OutdatedPackages),
        new("SoftwareCount", "Number of programs", "Software and updates", FieldTypes.Number, s => s.Facts?.SoftwareCount),
        new("LastHotfix", "Last Windows update installed", "Software and updates", FieldTypes.Date, s => s.Facts?.LastHotfix),

        new(Collection, "Collection", "Collections", FieldTypes.Collection, s => null),
    ];

    private static readonly Dictionary<string, InventoryField> ByName = All.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);

    public static InventoryField? Find(string name) => ByName.GetValueOrDefault(name);

    /// <summary>"Windows 11", "Server 2022" and so on, from the version and product type.</summary>
    public static string? WindowsRelease(ComputerFacts? facts)
    {
        if (facts?.OsVersion is not { } version || facts.ProductType is not { } type)
        {
            return null;
        }
        return WindowsReleases.All.LastOrDefault(r => WindowsReleases.Matches(r, version, type))?.Label;
    }
}
