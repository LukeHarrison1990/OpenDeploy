using System.Globalization;
using OpenDeploy.Protocol;

namespace OpenDeploy.Core.Inventory;

/// <summary>Kinds of change between two scans.</summary>
public static class ChangeKinds
{
    public const string Installed = "Installed";
    public const string Removed = "Removed";
    public const string Updated = "Updated";
    public const string Hotfix = "Update installed";
    public const string Windows = "Windows";
    public const string Hardware = "Hardware";
    public const string Administrators = "Administrators";
    public const string Added = "Added";
}

/// <summary>One thing that changed on a computer between two scans.</summary>
public sealed record InventoryChange(string Kind, string Item, string? Detail);

/// <summary>
/// Works out what changed between a computer's last scan and this one: programs installed,
/// removed and updated, Windows updates, hardware, and local administrators. Parts that
/// weren't scanned both times are left out, so a partial scan never looks like everything vanished.
/// </summary>
public static class ChangeDetector
{
    public static IReadOnlyList<InventoryChange> Compare(InventoryReport? before, InventoryReport after)
    {
        ArgumentNullException.ThrowIfNull(after);
        var changes = new List<InventoryChange>();
        if (before is null)
        {
            return changes;
        }
        bool Both(string scanner) =>
            before.Scanners.Contains(scanner, StringComparer.OrdinalIgnoreCase) &&
            after.Scanners.Contains(scanner, StringComparer.OrdinalIgnoreCase) &&
            !before.Errors.Any(e => e.StartsWith(scanner + ":", StringComparison.OrdinalIgnoreCase)) &&
            !after.Errors.Any(e => e.StartsWith(scanner + ":", StringComparison.OrdinalIgnoreCase));

        if (Both(Scanners.Software))
        {
            Software(before.Software, after.Software, changes);
        }
        if (Both(Scanners.Updates) && !Failed(before, "Windows Management") && !Failed(after, "Windows Management"))
        {
            var had = before.Hotfixes.Select(h => h.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var h in after.Hotfixes.Where(h => !had.Contains(h.Id)).OrderBy(h => h.Id, StringComparer.OrdinalIgnoreCase))
            {
                changes.Add(new InventoryChange(ChangeKinds.Hotfix, h.Id, h.Description));
            }
        }
        if (before.Os.Version is { } v1 && after.Os.Version is { } v2 && v1 != v2)
        {
            var from = Describe(before.Os);
            var to = Describe(after.Os);
            changes.Add(new InventoryChange(ChangeKinds.Windows, after.Os.Name ?? "Windows", $"{from} → {to}"));
        }
        if (Both(Scanners.System) && !Failed(before, "Windows Management") && !Failed(after, "Windows Management"))
        {
            Hardware("Memory", Memory(before.System.MemoryBytes), Memory(after.System.MemoryBytes), changes);
            Hardware("Processor", before.System.Processor, after.System.Processor, changes);
            Hardware("Serial number", before.System.SerialNumber, after.System.SerialNumber, changes);
            Hardware("Model", before.System.Model, after.System.Model, changes);
            Hardware("BIOS", before.System.BiosVersion, after.System.BiosVersion, changes);
        }
        if (Both(Scanners.Disks))
        {
            var old = before.Disks.ToDictionary(d => d.Drive, StringComparer.OrdinalIgnoreCase);
            foreach (var d in after.Disks)
            {
                if (!old.Remove(d.Drive, out var was))
                {
                    changes.Add(new InventoryChange(ChangeKinds.Hardware, $"Drive {d.Drive}", $"Added ({Size(d.SizeBytes)})"));
                }
                else if (Math.Abs(was.SizeBytes - d.SizeBytes) > 1L << 30)
                {
                    changes.Add(new InventoryChange(ChangeKinds.Hardware, $"Drive {d.Drive}", $"{Size(was.SizeBytes)} → {Size(d.SizeBytes)}"));
                }
                else if (was.BitLocker is not null && d.BitLocker is not null && was.BitLocker != d.BitLocker)
                {
                    changes.Add(new InventoryChange(ChangeKinds.Hardware, $"Drive {d.Drive}", $"BitLocker {was.BitLocker.ToLowerInvariant()} → {d.BitLocker.ToLowerInvariant()}"));
                }
            }
            foreach (var gone in old.Values)
            {
                changes.Add(new InventoryChange(ChangeKinds.Hardware, $"Drive {gone.Drive}", "Removed"));
            }
        }
        if (Both(Scanners.Users) && !Failed(before, "Windows Management") && !Failed(after, "Windows Management"))
        {
            var had = before.LocalAdministrators.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var has = after.LocalAdministrators.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var a in has.Except(had, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            {
                changes.Add(new InventoryChange(ChangeKinds.Administrators, a, "Became a local administrator"));
            }
            foreach (var a in had.Except(has, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            {
                changes.Add(new InventoryChange(ChangeKinds.Administrators, a, "No longer a local administrator"));
            }
        }
        return changes;
    }

    private static bool Failed(InventoryReport report, string prefix) =>
        report.Errors.Any(e => e.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static void Software(List<SoftwareItem> before, List<SoftwareItem> after, List<InventoryChange> changes)
    {
        // The same program can be installed for the computer and for a user: keep them apart.
        static string Key(SoftwareItem s) => s.User is null ? s.Name : $"{s.Name}\u0001{s.User}";
        static string Label(SoftwareItem s) => s.User is null ? s.Name : $"{s.Name} (for {s.User})";

        var old = before.GroupBy(Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var now = after.GroupBy(Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var (key, items) in now.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            var first = items[0];
            if (!old.TryGetValue(key, out var was))
            {
                changes.Add(new InventoryChange(ChangeKinds.Installed, Label(first), first.Version));
                continue;
            }
            var oldVersions = was.Select(w => w.Version ?? string.Empty).Order(StringComparer.OrdinalIgnoreCase).ToList();
            var newVersions = items.Select(w => w.Version ?? string.Empty).Order(StringComparer.OrdinalIgnoreCase).ToList();
            if (!oldVersions.SequenceEqual(newVersions, StringComparer.OrdinalIgnoreCase))
            {
                changes.Add(new InventoryChange(ChangeKinds.Updated, Label(first),
                    $"{Versions(oldVersions)} → {Versions(newVersions)}"));
            }
        }
        foreach (var (key, items) in old.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!now.ContainsKey(key))
            {
                changes.Add(new InventoryChange(ChangeKinds.Removed, Label(items[0]), items[0].Version));
            }
        }
    }

    private static string Versions(List<string> versions) =>
        string.Join(", ", versions.Select(v => v.Length == 0 ? "no version" : v));

    private static void Hardware(string what, string? before, string? after, List<InventoryChange> changes)
    {
        if (!string.IsNullOrWhiteSpace(before) && !string.IsNullOrWhiteSpace(after) &&
            !before.Trim().Equals(after.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            changes.Add(new InventoryChange(ChangeKinds.Hardware, what, $"{before.Trim()} → {after.Trim()}"));
        }
    }

    private static string Describe(OsDetails os) =>
        os.Release is { } r ? $"{r} ({os.Version})" : os.Version ?? "unknown";

    private static string? Memory(long? bytes) =>
        bytes is { } b ? string.Create(CultureInfo.InvariantCulture, $"{Math.Round(b / (1024.0 * 1024 * 1024))} GB") : null;

    private static string Size(long bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024 * 1024):0} GB");
}
