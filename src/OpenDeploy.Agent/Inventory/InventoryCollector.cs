using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using OpenDeploy.Protocol;

namespace OpenDeploy.Agent.Inventory;

/// <summary>
/// Scans the computer it runs on: reads scan.json, runs the chosen scanners and writes
/// inventory.json. A scanner that fails is noted in the report's Errors and the rest carry on,
/// so one broken part of Windows (often WMI) never loses the whole scan.
/// </summary>
public sealed class InventoryCollector(IInventorySource source, TimeProvider? time = null)
{
    private static readonly TimeSpan ScriptTimeout = TimeSpan.FromMinutes(5);
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Scans as scan.json in the folder asks (all scanners if there's none) and writes inventory.json there.</summary>
    public async Task<InventoryReport> RunAsync(string directory, CancellationToken ct = default)
    {
        var requestFile = Path.Combine(directory, ScanFiles.Request);
        var request = File.Exists(requestFile)
            ? InventoryJson.ReadRequest(await File.ReadAllTextAsync(requestFile, ct).ConfigureAwait(false))
            : new ScanRequest();
        var report = await ScanAsync(request, ct).ConfigureAwait(false);
        var log = Path.Combine(directory, ScanFiles.Log);
        try
        {
            await File.WriteAllLinesAsync(log,
                [$"{report.Scanned:yyyy-MM-dd HH:mm:ss}  Scanned {report.Computer} in {report.DurationSeconds:0.#}s: {string.Join(", ", report.Scanners)}", .. report.Errors.Select(e => "  " + e)],
                ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // The log is only for troubleshooting.
        }
        JobAgent.WriteAtomic(Path.Combine(directory, ScanFiles.Report), InventoryJson.Serialize(report));
        return report;
    }

    public async Task<InventoryReport> ScanAsync(ScanRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var watch = Stopwatch.StartNew();
        var report = new InventoryReport { Computer = source.ComputerName, Scanned = _time.GetLocalNow() };
        var chosen = request.Scanners.Count == 0
            ? [.. Scanners.All]
            : Scanners.All.Where(s => request.Scanners.Contains(s, StringComparer.OrdinalIgnoreCase)).ToList();
        report.Scanners = chosen;

        // The operating system is always read: every other part is shown against it.
        Try(report, Scanners.System, () => report.Os = source.ReadOs());
        if (chosen.Contains(Scanners.System))
        {
            Try(report, Scanners.System, () => report.System = source.ReadSystem());
        }
        if (chosen.Contains(Scanners.Software))
        {
            Try(report, Scanners.Software, () => report.Software = [.. source.ReadSoftware()
                .GroupBy(s => (s.Name, s.Version, s.User, s.Architecture))
                .Select(g => g.First())
                .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.User, StringComparer.OrdinalIgnoreCase)]);
        }
        if (chosen.Contains(Scanners.Disks))
        {
            Try(report, Scanners.Disks, () => report.Disks = [.. source.ReadDisks()]);
        }
        if (chosen.Contains(Scanners.Network))
        {
            Try(report, Scanners.Network, () => report.Network = [.. source.ReadNetwork()]);
        }
        if (chosen.Contains(Scanners.Users))
        {
            Try(report, Scanners.Users, () => report.Profiles = [.. source.ReadProfiles().OrderByDescending(p => p.LastUsed)]);
        }
        if (chosen.Contains(Scanners.Security))
        {
            Try(report, Scanners.Security, () => report.Security.SecureBoot = source.ReadSecureBoot());
        }

        // Everything that needs WMI, in one PowerShell run.
        var wmiParts = chosen.Where(s => s is Scanners.System or Scanners.Updates or Scanners.Disks or Scanners.Services
            or Scanners.Security or Scanners.Users or Scanners.Printers).ToList();
        if (wmiParts.Count > 0)
        {
            string output;
            try
            {
                output = await source.RunPowerShellAsync(InventoryScript.For(wmiParts), ScriptTimeout, ct).ConfigureAwait(false);
                ApplyWmi(report, output);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Errors.Add($"Windows Management Instrumentation: {Describe(ex)}");
            }
        }

        foreach (var custom in request.Custom)
        {
            await RunCustomAsync(report, custom, ct).ConfigureAwait(false);
        }

        report.DurationSeconds = Math.Round(watch.Elapsed.TotalSeconds, 1);
        return report;
    }

    private static void Try(InventoryReport report, string scanner, Action read)
    {
        try
        {
            read();
        }
#pragma warning disable CA1031 // A failing scanner is reported, never fatal.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            report.Errors.Add($"{scanner}: {Describe(ex)}");
        }
    }

    private static string Describe(Exception ex) => ex.Message.Trim();

    /// <summary>Takes the PowerShell script's JSON into the report.</summary>
    internal static void ApplyWmi(InventoryReport report, string output)
    {
        var json = LastJsonObject(output) ?? throw new InvalidDataException(
            "PowerShell didn't return any results" + (string.IsNullOrWhiteSpace(output) ? "." : ": " + Shorten(output)));
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        foreach (var e in Array(root, "errors"))
        {
            if (e.ValueKind == JsonValueKind.String)
            {
                report.Errors.Add(e.GetString()!);
            }
        }

        if (Object(root, "system") is { } s)
        {
            var sys = report.System;
            sys.Manufacturer = Text(s, "manufacturer") ?? sys.Manufacturer;
            sys.Model = Text(s, "model") ?? sys.Model;
            sys.SerialNumber = Clean(Text(s, "serial")) ?? sys.SerialNumber;
            sys.BiosVersion = Text(s, "biosVersion") ?? sys.BiosVersion;
            sys.BiosDate = Date(s, "biosDate") ?? sys.BiosDate;
            sys.Processor = Text(s, "processor")?.Trim() ?? sys.Processor;
            sys.Cores = Int(s, "cores") ?? sys.Cores;
            sys.LogicalProcessors = Int(s, "logical") ?? sys.LogicalProcessors;
            sys.MemoryBytes = Long(s, "memory") ?? sys.MemoryBytes;
            sys.Domain = Text(s, "domain") ?? sys.Domain;
            sys.PartOfDomain = Bool(s, "partOfDomain") ?? sys.PartOfDomain;
            sys.LoggedOnUser = Text(s, "user") ?? sys.LoggedOnUser;
            sys.LastBoot = Date(s, "lastBoot") ?? sys.LastBoot;
            report.Os.InstallDate ??= Date(s, "installDate");
            var chassis = Array(s, "chassis").Where(c => c.ValueKind == JsonValueKind.Number).Select(c => c.GetInt32()).ToList();
            sys.Chassis = Chassis(chassis, sys.Manufacturer, sys.Model) ?? sys.Chassis;
        }

        if (Has(root, "hotfixes"))
        {
            report.Hotfixes = [.. Array(root, "hotfixes")
                .Select(h => new HotfixItem { Id = Text(h, "id") ?? string.Empty, Description = Text(h, "description"), InstalledOn = Date(h, "installed") })
                .Where(h => h.Id.Length > 0)
                .DistinctBy(h => h.Id, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(h => h.InstalledOn)];
        }

        foreach (var b in Array(root, "bitlocker"))
        {
            var drive = Text(b, "drive");
            var disk = report.Disks.FirstOrDefault(d => d.Drive.Equals(drive, StringComparison.OrdinalIgnoreCase));
            if (disk is not null)
            {
                disk.BitLocker = Int(b, "protection") == 1 ? "On" : "Off";
            }
        }

        if (Has(root, "services"))
        {
            report.Services = [.. Array(root, "services")
                .Select(v => new ServiceItem
                {
                    Name = Text(v, "name") ?? string.Empty,
                    DisplayName = Text(v, "display"),
                    State = Text(v, "state"),
                    StartMode = Text(v, "start"),
                    Account = Text(v, "account"),
                })
                .Where(v => v.Name.Length > 0)
                .OrderBy(v => v.DisplayName ?? v.Name, StringComparer.OrdinalIgnoreCase)];
        }

        if (Object(root, "security") is { } sec)
        {
            var info = report.Security;
            info.TpmPresent = Bool(sec, "tpm") ?? info.TpmPresent;
            info.TpmVersion = Text(sec, "tpmVersion") ?? info.TpmVersion;
            info.AntivirusName = Text(sec, "avName") ?? info.AntivirusName;
            info.AntivirusEnabled = Bool(sec, "avEnabled") ?? info.AntivirusEnabled;
            info.RealTimeProtection = Bool(sec, "realTime") ?? info.RealTimeProtection;
            info.AntivirusSignatures = Text(sec, "signatures") ?? info.AntivirusSignatures;
            info.AntivirusUpdated = Date(sec, "avUpdated") ?? info.AntivirusUpdated;
            info.FirewallOn = Bool(sec, "firewall") ?? info.FirewallOn;
        }

        if (Has(root, "admins"))
        {
            report.LocalAdministrators = [.. Array(root, "admins")
                .Where(a => a.ValueKind == JsonValueKind.String)
                .Select(a => a.GetString()!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)];
        }

        if (Has(root, "printers"))
        {
            report.Printers = [.. Array(root, "printers")
                .Select(p => new PrinterItem { Name = Text(p, "name") ?? string.Empty, Driver = Text(p, "driver"), Port = Text(p, "port"), Default = Bool(p, "default") ?? false })
                .Where(p => p.Name.Length > 0)];
        }

        if (Has(root, "shares"))
        {
            report.Shares = [.. Array(root, "shares")
                .Select(p => new ShareItem { Name = Text(p, "name") ?? string.Empty, Path = Text(p, "path"), Description = Text(p, "description") })
                .Where(p => p.Name.Length > 0)];
        }
    }

    private async Task RunCustomAsync(InventoryReport report, CustomScanner scanner, CancellationToken ct)
    {
        var name = string.IsNullOrWhiteSpace(scanner.Name) ? scanner.Type : scanner.Name.Trim();
        try
        {
            switch (scanner.Type.ToUpperInvariant())
            {
                case "REGISTRY":
                    Add(source.ReadRegistryValues(Required(scanner.Path, "a registry key"), string.IsNullOrWhiteSpace(scanner.ValueName) ? null : scanner.ValueName));
                    break;
                case "FILE":
                    Add(source.ReadFile(Required(scanner.Path, "a file")));
                    break;
                case "POWERSHELL":
                    var output = await source.RunPowerShellAsync(InventoryScript.Custom(Required(scanner.Script, "a script")), ScriptTimeout, ct).ConfigureAwait(false);
                    AddRows(output);
                    break;
                default:
                    throw new InvalidDataException($"'{scanner.Type}' isn't a kind of custom scanner. Use Registry, File or PowerShell.");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            report.Errors.Add($"{name}: {Describe(ex)}");
        }

        void Add(IEnumerable<NamedValue> values) =>
            report.Custom.AddRange(values.Select(v => new CustomValue { Scanner = name, Name = v.Name, Value = v.Value }));

        void AddRows(string output)
        {
            var json = LastJsonArrayOrObject(output) ?? throw new InvalidDataException(
                "The script didn't output anything OpenDeploy could read" + (string.IsNullOrWhiteSpace(output) ? "." : ": " + Shorten(output)));
            using var doc = JsonDocument.Parse(json);
            var rows = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : [doc.RootElement];
            for (var i = 0; i < rows.Count; i++)
            {
                if (rows[i].ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                foreach (var p in rows[i].EnumerateObject())
                {
                    report.Custom.Add(new CustomValue
                    {
                        Scanner = name,
                        Row = i,
                        Name = p.Name,
                        Value = p.Value.ValueKind switch
                        {
                            JsonValueKind.Null or JsonValueKind.Undefined => null,
                            JsonValueKind.String => p.Value.GetString(),
                            _ => p.Value.GetRawText(),
                        },
                    });
                }
            }
        }
    }

    private static string Required(string? value, string what) =>
        string.IsNullOrWhiteSpace(value) ? throw new InvalidDataException($"The scanner needs {what}.") : value.Trim();

    /// <summary>Desktop, Laptop, Server or Virtual machine, from the SMBIOS chassis types and the model.</summary>
    internal static string? Chassis(IReadOnlyList<int> types, string? manufacturer, string? model)
    {
        var text = $"{manufacturer} {model}";
        if (VirtualHints.Any(h => text.Contains(h, StringComparison.OrdinalIgnoreCase)))
        {
            return "Virtual machine";
        }
        foreach (var t in types)
        {
            switch (t)
            {
                case 8 or 9 or 10 or 11 or 12 or 14 or 18 or 21 or 30 or 31 or 32:
                    return "Laptop";
                case 17 or 23 or 28:
                    return "Server";
                case 3 or 4 or 5 or 6 or 7 or 13 or 15 or 16 or 24 or 34 or 35 or 36:
                    return "Desktop";
            }
        }
        return types.Count > 0 ? "Other" : null;
    }

    private static readonly string[] VirtualHints = ["Virtual Machine", "VMware", "VirtualBox", "QEMU", "KVM", "Xen", "Parallels", "HVM domU"];

    /// <summary>Serial numbers that firmware leaves as placeholders count as none.</summary>
    private static string? Clean(string? serial)
    {
        var s = serial?.Trim();
        return string.IsNullOrEmpty(s) || s.Trim('0').Length == 0 ||
               s.Contains("To be filled", StringComparison.OrdinalIgnoreCase) || s.Contains("Default string", StringComparison.OrdinalIgnoreCase) ||
               s.Equals("System Serial Number", StringComparison.OrdinalIgnoreCase) || s.Equals("None", StringComparison.OrdinalIgnoreCase)
            ? null
            : s;
    }

    private static string? LastJsonObject(string output)
    {
        // Anything a profile or module printed comes first; the results are the last line.
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Reverse())
        {
            if (line.StartsWith('{') && line.EndsWith('}'))
            {
                return line;
            }
        }
        return null;
    }

    private static string? LastJsonArrayOrObject(string output)
    {
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Reverse())
        {
            if ((line.StartsWith('[') && line.EndsWith(']')) || (line.StartsWith('{') && line.EndsWith('}')))
            {
                return line;
            }
        }
        return null;
    }

    private static string Shorten(string text)
    {
        var t = text.Trim().ReplaceLineEndings(" ");
        return t.Length > 300 ? t[..300] + "…" : t;
    }

    private static bool Has(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null;

    private static JsonElement? Object(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    private static List<JsonElement> Array(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v))
        {
            return [];
        }
        // Windows PowerShell writes a one-item list as the item itself.
        return v.ValueKind switch
        {
            JsonValueKind.Array => [.. v.EnumerateArray()],
            JsonValueKind.Null or JsonValueKind.Undefined => [],
            _ => [v],
        };
    }

    private static string? Text(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v))
        {
            return null;
        }
        var s = v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.GetRawText(),
            _ => null,
        };
        return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    private static long? Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n
        : Text(e, name) is { } s && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p
        : null;

    private static int? Int(JsonElement e, string name) => Long(e, name) is { } n and >= int.MinValue and <= int.MaxValue ? (int)n : null;

    private static bool? Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => v.GetRawText() != "0",
            _ => null,
        } : null;

    private static DateTimeOffset? Date(JsonElement e, string name) =>
        Text(e, name) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d) && d.Year > 1601 ? d : null;
}
