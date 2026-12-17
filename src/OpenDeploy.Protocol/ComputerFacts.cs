namespace OpenDeploy.Protocol;

/// <summary>
/// The headline facts about a computer from its latest scan: what the computer list shows and
/// most collection rules look at. Kept beside the full report so lists don't have to read it.
/// </summary>
public sealed class ComputerFacts
{
    public string? OsName { get; set; }
    public string? OsVersion { get; set; }
    public string? OsRelease { get; set; }
    public int? OsBuild { get; set; }
    public string? ProductType { get; set; }
    public string? Edition { get; set; }
    public DateTimeOffset? OsInstalled { get; set; }

    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    public string? SerialNumber { get; set; }
    public string? Chassis { get; set; }
    public string? BiosVersion { get; set; }
    public string? Processor { get; set; }
    public int? Cores { get; set; }
    public long? MemoryBytes { get; set; }
    public string? Architecture { get; set; }

    public string? Domain { get; set; }
    public string? LoggedOnUser { get; set; }
    public DateTimeOffset? LastBoot { get; set; }
    public bool? RestartPending { get; set; }

    public List<string> IpAddresses { get; set; } = [];
    public List<string> MacAddresses { get; set; } = [];

    /// <summary>The Windows drive, usually C:.</summary>
    public string? SystemDrive { get; set; }
    public long? SystemDriveSize { get; set; }
    public long? SystemDriveFree { get; set; }
    public string? SystemDriveBitLocker { get; set; }

    /// <summary>The fixed drive with the least free space, as a percentage.</summary>
    public double? LowestFreePercent { get; set; }

    public bool? TpmPresent { get; set; }
    public string? TpmVersion { get; set; }
    public bool? SecureBoot { get; set; }
    public string? Antivirus { get; set; }
    public bool? AntivirusOn { get; set; }
    public DateTimeOffset? AntivirusUpdated { get; set; }
    public bool? FirewallOn { get; set; }

    public int SoftwareCount { get; set; }
    public int HotfixCount { get; set; }
    public DateTimeOffset? LastHotfix { get; set; }
    public List<string> LocalAdministrators { get; set; } = [];
    public List<string> Users { get; set; } = [];

    /// <summary>Takes the facts from a scan.</summary>
    public static ComputerFacts From(InventoryReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var s = report.System;
        var systemDrive = report.Disks.FirstOrDefault(d => d.Drive.Equals("C:", StringComparison.OrdinalIgnoreCase)) ?? report.Disks.FirstOrDefault();
        var free = report.Disks.Where(d => d.SizeBytes > 0).Select(d => 100.0 * d.FreeBytes / d.SizeBytes).ToList();
        return new ComputerFacts
        {
            OsName = report.Os.Name,
            OsVersion = report.Os.Version,
            OsRelease = report.Os.Release,
            OsBuild = report.Os.Build,
            ProductType = report.Os.ProductType,
            Edition = report.Os.Edition,
            OsInstalled = report.Os.InstallDate,
            Manufacturer = s.Manufacturer,
            Model = s.Model,
            SerialNumber = s.SerialNumber,
            Chassis = s.Chassis,
            BiosVersion = s.BiosVersion,
            Processor = s.Processor,
            Cores = s.Cores,
            MemoryBytes = s.MemoryBytes,
            Architecture = s.Architecture,
            Domain = s.Domain,
            LoggedOnUser = s.LoggedOnUser,
            LastBoot = s.LastBoot,
            RestartPending = s.RestartPending,
            IpAddresses = [.. report.Network.SelectMany(n => n.Addresses).Distinct(StringComparer.OrdinalIgnoreCase)],
            MacAddresses = [.. report.Network.Select(n => n.MacAddress).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)],
            SystemDrive = systemDrive?.Drive,
            SystemDriveSize = systemDrive?.SizeBytes,
            SystemDriveFree = systemDrive?.FreeBytes,
            SystemDriveBitLocker = systemDrive?.BitLocker,
            LowestFreePercent = free.Count > 0 ? Math.Round(free.Min(), 1) : null,
            TpmPresent = report.Security.TpmPresent,
            TpmVersion = report.Security.TpmVersion,
            SecureBoot = report.Security.SecureBoot,
            Antivirus = report.Security.AntivirusName,
            AntivirusOn = report.Security.AntivirusEnabled,
            AntivirusUpdated = report.Security.AntivirusUpdated,
            FirewallOn = report.Security.FirewallOn,
            SoftwareCount = report.Software.Count,
            HotfixCount = report.Hotfixes.Count,
            LastHotfix = report.Hotfixes.Max(h => h.InstalledOn),
            LocalAdministrators = [.. report.LocalAdministrators],
            Users = [.. report.Profiles.Select(p => p.User)],
        };
    }
}
