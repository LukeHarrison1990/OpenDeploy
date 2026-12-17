using OpenDeploy.Protocol;

namespace OpenDeploy.Agent.Inventory;

/// <summary>A registry value or file property found by a custom scanner.</summary>
public sealed record NamedValue(string Name, string? Value);

/// <summary>
/// What a scan reads from the computer it runs on. <see cref="WindowsInventorySource"/> is the
/// real computer; tests use a pretend one, so <see cref="InventoryCollector"/> is tested anywhere.
/// </summary>
public interface IInventorySource
{
    string ComputerName { get; }

    /// <summary>Windows' name, version and release, from the registry.</summary>
    OsDetails ReadOs();

    /// <summary>What the registry knows: manufacturer, model, BIOS, processor, time zone, restart pending.</summary>
    SystemInfo ReadSystem();

    /// <summary>Programs and Features for the computer, and for each user with a profile.</summary>
    IReadOnlyList<SoftwareItem> ReadSoftware();

    /// <summary>Fixed drives, with size and free space.</summary>
    IReadOnlyList<DiskItem> ReadDisks();

    /// <summary>Network adapters that are connected.</summary>
    IReadOnlyList<NetworkAdapter> ReadNetwork();

    /// <summary>Accounts with a profile on the computer.</summary>
    IReadOnlyList<UserProfileItem> ReadProfiles();

    /// <summary>Whether UEFI Secure Boot is on (false on BIOS computers).</summary>
    bool? ReadSecureBoot();

    /// <summary>Values in a registry key, or just one of them. Empty if the key isn't there.</summary>
    IReadOnlyList<NamedValue> ReadRegistryValues(string path, string? valueName);

    /// <summary>Whether a file exists, and its version, size and date.</summary>
    IReadOnlyList<NamedValue> ReadFile(string path);

    /// <summary>Runs a Windows PowerShell script and returns what it printed.</summary>
    Task<string> RunPowerShellAsync(string script, TimeSpan timeout, CancellationToken ct);
}
