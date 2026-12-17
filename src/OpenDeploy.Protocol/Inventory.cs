using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenDeploy.Protocol;

/// <summary>
/// scan.json: asks the runner to scan the computer instead of running a job. The runner
/// writes <see cref="InventoryReport"/> to inventory.json in the same folder.
/// </summary>
public sealed class ScanRequest
{
    public string RunId { get; set; } = string.Empty;

    /// <summary>The built-in scanners to run (<see cref="Scanners"/>). Empty: all of them.</summary>
    public List<string> Scanners { get; set; } = [];

    public List<CustomScanner> Custom { get; set; } = [];
}

/// <summary>The built-in scanners. Each fills one part of <see cref="InventoryReport"/>.</summary>
public static class Scanners
{
    public const string System = "System";
    public const string Software = "Software";
    public const string Updates = "Updates";
    public const string Disks = "Disks";
    public const string Network = "Network";
    public const string Services = "Services";
    public const string Security = "Security";
    public const string Users = "Users";
    public const string Printers = "Printers";

    public static readonly IReadOnlyList<string> All = [System, Software, Updates, Disks, Network, Services, Security, Users, Printers];

    public static bool Includes(IReadOnlyCollection<string> chosen, string scanner) =>
        chosen.Count == 0 || chosen.Contains(scanner, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Something extra to collect on every scan, such as a registry value or a script's output.</summary>
public sealed class CustomScanner
{
    public string Name { get; set; } = string.Empty;

    /// <summary><see cref="CustomScannerTypes"/>.</summary>
    public string Type { get; set; } = CustomScannerTypes.Registry;

    /// <summary>Registry: the key (HKLM:\...). File: the file.</summary>
    public string? Path { get; set; }

    /// <summary>Registry: one value to read. Empty: every value in the key.</summary>
    public string? ValueName { get; set; }

    /// <summary>PowerShell: a script. Each object it outputs becomes a row; its properties the columns.</summary>
    public string? Script { get; set; }
}

public static class CustomScannerTypes
{
    public const string Registry = "Registry";
    public const string File = "File";
    public const string PowerShell = "PowerShell";

    public static readonly IReadOnlyList<string> All = [Registry, File, PowerShell];
}

/// <summary>inventory.json: everything a scan found. Parts not scanned (or that failed) are left empty.</summary>
public sealed class InventoryReport
{
    public string Computer { get; set; } = string.Empty;
    public DateTimeOffset Scanned { get; set; }
    public double DurationSeconds { get; set; }

    /// <summary>The scanners that ran, so an empty list means "none found" rather than "not scanned".</summary>
    public List<string> Scanners { get; set; } = [];

    /// <summary>Scanners that failed, as "Scanner: what went wrong". The rest of the scan still counts.</summary>
    public List<string> Errors { get; set; } = [];

    public SystemInfo System { get; set; } = new();
    public OsDetails Os { get; set; } = new();
    public List<SoftwareItem> Software { get; set; } = [];
    public List<HotfixItem> Hotfixes { get; set; } = [];
    public List<DiskItem> Disks { get; set; } = [];
    public List<NetworkAdapter> Network { get; set; } = [];
    public List<ServiceItem> Services { get; set; } = [];
    public SecurityInfo Security { get; set; } = new();
    public List<string> LocalAdministrators { get; set; } = [];

    /// <summary>Accounts with a profile on the computer, most recently used first.</summary>
    public List<UserProfileItem> Profiles { get; set; } = [];

    public List<PrinterItem> Printers { get; set; } = [];
    public List<ShareItem> Shares { get; set; } = [];
    public List<CustomValue> Custom { get; set; } = [];
}

public sealed class SystemInfo
{
    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    public string? SerialNumber { get; set; }

    /// <summary>Desktop, Laptop, Server, Virtual machine or Other.</summary>
    public string? Chassis { get; set; }

    public string? BiosVersion { get; set; }
    public DateTimeOffset? BiosDate { get; set; }
    public string? Processor { get; set; }
    public int? Cores { get; set; }
    public int? LogicalProcessors { get; set; }
    public long? MemoryBytes { get; set; }

    /// <summary>x64, x86 or arm64.</summary>
    public string? Architecture { get; set; }

    /// <summary>The Active Directory domain, or the workgroup when <see cref="PartOfDomain"/> is false.</summary>
    public string? Domain { get; set; }
    public bool? PartOfDomain { get; set; }

    public string? LoggedOnUser { get; set; }
    public DateTimeOffset? LastBoot { get; set; }
    public string? TimeZone { get; set; }

    /// <summary>Windows is waiting for a restart to finish installing something.</summary>
    public bool? RestartPending { get; set; }
}

public sealed class OsDetails
{
    /// <summary>e.g. Windows 11 Pro.</summary>
    public string? Name { get; set; }

    /// <summary>e.g. 10.0.22631.4460 (with the update revision).</summary>
    public string? Version { get; set; }

    /// <summary>e.g. 23H2.</summary>
    public string? Release { get; set; }

    public int? Build { get; set; }

    /// <summary>Workstation, Server or DomainController.</summary>
    public string? ProductType { get; set; }

    public string? Edition { get; set; }
    public DateTimeOffset? InstallDate { get; set; }
}

/// <summary>An entry in Programs and Features, for the whole computer or one user.</summary>
public sealed class SoftwareItem
{
    public string Name { get; set; } = string.Empty;
    public string? Version { get; set; }
    public string? Publisher { get; set; }
    public string? InstallDate { get; set; }

    /// <summary>x64 or x86 for programs installed for the computer; empty for a user's.</summary>
    public string? Architecture { get; set; }

    /// <summary>The user it's installed for (DOMAIN\name or the profile folder's name), or null for every user.</summary>
    public string? User { get; set; }

    public bool WindowsInstaller { get; set; }
}

public sealed class HotfixItem
{
    /// <summary>e.g. KB5044284.</summary>
    public string Id { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTimeOffset? InstalledOn { get; set; }
}

public sealed class DiskItem
{
    /// <summary>e.g. C:.</summary>
    public string Drive { get; set; } = string.Empty;
    public string? Label { get; set; }
    public string? FileSystem { get; set; }
    public long SizeBytes { get; set; }
    public long FreeBytes { get; set; }

    /// <summary>On, Off, or null when BitLocker isn't available.</summary>
    public string? BitLocker { get; set; }
}

public sealed class NetworkAdapter
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>As 00-11-22-33-44-55.</summary>
    public string? MacAddress { get; set; }

    public List<string> Addresses { get; set; } = [];
    public List<string> Gateways { get; set; } = [];
    public List<string> DnsServers { get; set; } = [];
    public bool? Dhcp { get; set; }
    public long? SpeedMbps { get; set; }
}

public sealed class ServiceItem
{
    public string Name { get; set; } = string.Empty;
    public string? DisplayName { get; set; }

    /// <summary>Running, Stopped, ...</summary>
    public string? State { get; set; }

    /// <summary>Auto, Manual, Disabled, ...</summary>
    public string? StartMode { get; set; }

    public string? Account { get; set; }
}

public sealed class SecurityInfo
{
    public bool? TpmPresent { get; set; }
    public string? TpmVersion { get; set; }
    public bool? SecureBoot { get; set; }
    public string? AntivirusName { get; set; }
    public bool? AntivirusEnabled { get; set; }
    public bool? RealTimeProtection { get; set; }
    public string? AntivirusSignatures { get; set; }
    public DateTimeOffset? AntivirusUpdated { get; set; }
    public bool? FirewallOn { get; set; }
}

public sealed class UserProfileItem
{
    public string User { get; set; } = string.Empty;
    public string? Path { get; set; }
    public DateTimeOffset? LastUsed { get; set; }
}

public sealed class PrinterItem
{
    public string Name { get; set; } = string.Empty;
    public string? Driver { get; set; }
    public string? Port { get; set; }
    public bool Default { get; set; }
}

public sealed class ShareItem
{
    public string Name { get; set; } = string.Empty;
    public string? Path { get; set; }
    public string? Description { get; set; }
}

/// <summary>One value a custom scanner found. Row numbers the objects a script output (0 otherwise).</summary>
public sealed class CustomValue
{
    public string Scanner { get; set; } = string.Empty;
    public int Row { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Value { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ScanRequest))]
[JsonSerializable(typeof(InventoryReport))]
public sealed partial class InventoryJson : JsonSerializerContext
{
    public static string Serialize(ScanRequest request) => JsonSerializer.Serialize(request, Default.ScanRequest);
    public static string Serialize(InventoryReport report) => JsonSerializer.Serialize(report, Default.InventoryReport);

    public static ScanRequest ReadRequest(string json) =>
        JsonSerializer.Deserialize(json, Default.ScanRequest) ?? throw new InvalidDataException("scan.json is empty.");

    public static InventoryReport? ReadReport(string json) => JsonSerializer.Deserialize(json, Default.InventoryReport);
}

/// <summary>Names of the files in a scan folder.</summary>
public static class ScanFiles
{
    public const string Request = "scan.json";
    public const string Report = "inventory.json";
    public const string Log = "scan.log";
}
