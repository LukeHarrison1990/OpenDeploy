using OpenDeploy.Agent.Inventory;
using OpenDeploy.Protocol;

namespace OpenDeploy.Engine.Tests;

/// <summary>A pretend computer to scan: what each reader returns, and what PowerShell prints.</summary>
public sealed class FakeInventorySource : IInventorySource
{
    public string ComputerName { get; set; } = "PC01";
    public OsDetails Os { get; set; } = new() { Name = "Windows 11 Pro", Version = "10.0.22631.4460", Build = 22631, Release = "23H2", ProductType = "Workstation" };
    public SystemInfo System { get; set; } = new() { Manufacturer = "Dell Inc.", Model = "OptiPlex 7010", Architecture = "x64" };
    public List<SoftwareItem> Software { get; } = [];
    public List<DiskItem> Disks { get; } = [new() { Drive = "C:", SizeBytes = 256L << 30, FreeBytes = 100L << 30, FileSystem = "NTFS" }];
    public List<NetworkAdapter> Network { get; } = [new() { Name = "Ethernet", MacAddress = "00-11-22-33-44-55", Addresses = ["10.0.0.21"] }];
    public List<UserProfileItem> Profiles { get; } = [];
    public bool? SecureBoot { get; set; } = true;
    public Dictionary<string, List<NamedValue>> RegistryValues { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What PowerShell prints, by a word in the script (the inventory script contains "Get-HotFix").</summary>
    public Dictionary<string, string> PowerShell { get; } = new(StringComparer.Ordinal);

    public List<string> Scripts { get; } = [];
    public Exception? SoftwareFails { get; set; }

    public OsDetails ReadOs() => Os;
    public SystemInfo ReadSystem() => System;
    public IReadOnlyList<SoftwareItem> ReadSoftware() => SoftwareFails is { } ex ? throw ex : Software;
    public IReadOnlyList<DiskItem> ReadDisks() => Disks;
    public IReadOnlyList<NetworkAdapter> ReadNetwork() => Network;
    public IReadOnlyList<UserProfileItem> ReadProfiles() => Profiles;
    public bool? ReadSecureBoot() => SecureBoot;

    public IReadOnlyList<NamedValue> ReadRegistryValues(string path, string? valueName) =>
        RegistryValues.TryGetValue(path, out var v) ? [.. v.Where(x => valueName is null || x.Name == valueName)] : [];

    public IReadOnlyList<NamedValue> ReadFile(string path) => [new("Exists", "False")];

    public Task<string> RunPowerShellAsync(string script, TimeSpan timeout, CancellationToken ct)
    {
        Scripts.Add(script);
        var match = PowerShell.FirstOrDefault(kv => script.Contains(kv.Key, StringComparison.Ordinal));
        return Task.FromResult(match.Value ?? "{\"errors\":[]}");
    }

    /// <summary>Typical output of the inventory script from Windows PowerShell 5.1.</summary>
    public const string WmiOutput = """
        WARNING: something a profile printed
        {"errors":["Printers: The RPC server is unavailable."],"system":{"manufacturer":"Dell Inc.","model":"Latitude 5440","serial":"7XK2LZ3","biosVersion":"1.12.1","biosDate":"2024-03-04T00:00:00.0000000+00:00","processor":"13th Gen Intel(R) Core(TM) i5-1345U ","cores":10,"logical":12,"memory":17179869184,"domain":"school.local","partOfDomain":true,"user":"SCHOOL\\jsmith","lastBoot":"2024-12-16T08:01:02.0000000+00:00","installDate":"2023-09-01T10:00:00.0000000+01:00","chassis":10},"hotfixes":[{"id":"KB5044284","description":"Security Update","installed":"2024-11-14T00:00:00.0000000+00:00"},{"id":"KB5043080","description":"Update","installed":null}],"bitlocker":{"drive":"C:","protection":1},"services":[{"name":"Spooler","display":"Print Spooler","state":"Running","start":"Auto","account":"LocalSystem"}],"security":{"tpm":true,"tpmVersion":"2.0","avName":"Microsoft Defender Antivirus","avEnabled":true,"realTime":true,"signatures":"1.421.1","avUpdated":"2024-12-17T06:00:00.0000000+00:00","firewall":true},"admins":["PC01\\Administrator","SCHOOL\\Domain Admins"]}
        """;
}
