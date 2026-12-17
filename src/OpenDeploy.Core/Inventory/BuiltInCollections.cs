using System.Globalization;
using OpenDeploy.Core.Common;
using OpenDeploy.Core.Packages;
using OpenDeploy.Protocol;

namespace OpenDeploy.Core.Inventory;

/// <summary>A package that checks the installed version before it runs, and so knows which computers it would update.</summary>
/// <param name="Patterns">Programs and Features names it looks for (wildcards).</param>
/// <param name="Version">The version it installs.</param>
public sealed record VersionCheckedPackage(string Package, IReadOnlyList<string> Patterns, string Version);

/// <summary>
/// The collections OpenDeploy makes itself: status, Windows releases, hardware, security, and
/// one per package that checks versions ("outdated" collections), which stay up to date as
/// packages are updated from the library.
/// </summary>
public static class BuiltInCollections
{
    public const string Prefix = "builtin:";
    public const string AllComputers = Prefix + "all";
    public const string OutdatedFolder = Prefix + "outdated";

    public static IReadOnlyList<CollectionDefinition> Create(IEnumerable<VersionCheckedPackage> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        var list = new List<CollectionDefinition>
        {
            Dynamic(AllComputers, "All computers", null, "Every computer in the inventory.", RuleMatch.All, Rule("Name", Operators.Like, "*")),

            Folder("status", "Status", "Online, offline and scanning."),
            Dynamic("online", "Online", "status", "Answered the last check.", RuleMatch.All, Rule("Online", Operators.IsTrue)),
            Dynamic("offline", "Offline", "status", "Didn't answer the last check.", RuleMatch.All, Rule("Online", Operators.IsFalse)),
            Dynamic("never-scanned", "Never scanned", "status", "Added, but not scanned yet.", RuleMatch.All, Rule("LastScan", Operators.IsEmpty)),
            Dynamic("not-scanned-7", "Not scanned for 7 days", "status", "No successful scan in the last week.", RuleMatch.All,
                Rule("LastScan", Operators.OlderThanDays, "7")),
            Dynamic("scan-problems", "Scan problems", "status", "The last scan failed, or some of it did.", RuleMatch.Any,
                Rule("ScanStatus", Operators.Is, "Failed"), Rule("ScanStatus", Operators.Is, "Partial")),
            Dynamic("restart-pending", "Restart pending", "status", "Windows is waiting for a restart to finish installing updates.", RuleMatch.All,
                Rule("RestartPending", Operators.IsTrue)),

            Folder("windows", "Windows", "By Windows release."),
        };
        foreach (var release in WindowsReleases.All.Reverse())
        {
            list.Add(Dynamic("windows-" + release.Name.ToLowerInvariant(), release.Label, "windows", $"Computers running {release.Label}.", RuleMatch.All,
                Rule("WindowsRelease", Operators.Is, release.Label)));
        }

        list.AddRange(
        [
            Folder("hardware", "Hardware", "Kinds of computer, memory and disk space."),
            Dynamic("laptops", "Laptops", "hardware", null, RuleMatch.All, Rule("Chassis", Operators.Is, "Laptop")),
            Dynamic("desktops", "Desktops", "hardware", null, RuleMatch.All, Rule("Chassis", Operators.Is, "Desktop")),
            Dynamic("virtual", "Virtual machines", "hardware", null, RuleMatch.All, Rule("Chassis", Operators.Is, "Virtual machine")),
            Dynamic("servers", "Servers", "hardware", "Computers running a server edition of Windows.", RuleMatch.All, Rule("ProductType", Operators.NotEquals, "Workstation"),
                Rule("ProductType", Operators.IsNotEmpty)),
            Dynamic("low-disk", "Low disk space", "hardware", "A drive with less than 10% free.", RuleMatch.All, Rule("LowestFreePercent", Operators.LessThan, "10")),
            Dynamic("low-memory", "Less than 8 GB of memory", "hardware", null, RuleMatch.All, Rule("Memory", Operators.LessThan, "7.5")),

            Folder("security", "Security", "Encryption, Secure Boot, antivirus and the firewall."),
            Dynamic("bitlocker-off", "BitLocker off", "security", "The Windows drive isn't protected by BitLocker.", RuleMatch.All, Rule("BitLocker", Operators.Is, "Off")),
            Dynamic("no-tpm2", "No TPM 2.0", "security", "No TPM, or an older one: Windows 11 needs TPM 2.0.", RuleMatch.All,
                Rule("ProductType", Operators.Is, "Workstation"),
                Group(RuleMatch.Any, Rule("TpmPresent", Operators.IsFalse), Rule("TpmVersion", Operators.LessThan, "2.0"))),
            Dynamic("secure-boot-off", "Secure Boot off", "security", null, RuleMatch.All, Rule("SecureBoot", Operators.IsFalse)),
            Dynamic("antivirus", "Antivirus off or out of date", "security", "Antivirus turned off, or definitions more than 7 days old.", RuleMatch.Any,
                Rule("AntivirusOn", Operators.IsFalse),
                Group(RuleMatch.All, Rule("AntivirusUpdated", Operators.IsNotEmpty), Rule("AntivirusUpdated", Operators.OlderThanDays, "7"))),
            Dynamic("firewall-off", "Firewall off", "security", "One or more Windows Firewall profiles are off.", RuleMatch.All, Rule("FirewallOn", Operators.IsFalse)),

            Folder("outdated", "Outdated software",
                "For each package that checks versions: the computers with an older version installed, which deploying the package would update."),
        ]);

        foreach (var p in packages.OrderBy(p => p.Package, StringComparer.OrdinalIgnoreCase))
        {
            var rules = p.Patterns.Select(pattern => new CollectionRule
            {
                Field = InventoryFields.Application,
                Operator = Operators.Installed,
                Value = pattern,
                VersionOperator = Operators.LessThan,
                Version = p.Version,
            }).ToList();
            var c = Dynamic("outdated-" + p.Package.ToLowerInvariant(), p.Package, "outdated",
                $"Have {string.Join(" or ", p.Patterns.Select(Wildcard.Unescape))} older than {p.Version}, the version in the package.",
                RuleMatch.Any, [.. rules]);
            c.Package = p.Package;
            list.Add(c);
        }
        return list;
    }

    /// <summary>The packages whose Application condition says which programs and version they install.</summary>
    public static IReadOnlyList<VersionCheckedPackage> VersionChecked(IEnumerable<StoredPackage> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        var list = new List<VersionCheckedPackage>();
        foreach (var p in packages)
        {
            var check = p.Definition.Conditions.FirstOrDefault(c =>
                c.Type.Equals(ConditionTypes.Application, StringComparison.OrdinalIgnoreCase) &&
                c.Name.Count > 0 && !string.IsNullOrWhiteSpace(c.Version) &&
                (c.State ?? string.Empty).ToUpperInvariant() is "NOTINSTALLEDOROLDER" or "OLDERTHAN");
            if (check is not null)
            {
                list.Add(new VersionCheckedPackage(p.Name, [.. check.Name], check.Version!.Trim()));
            }
        }
        return list;
    }

    public static bool IsBuiltIn(string id) => id.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    private static CollectionDefinition Folder(string id, string name, string? description) => new()
    {
        Id = Prefix + id,
        Name = name,
        Description = description,
        Kind = CollectionKinds.Folder,
        BuiltIn = true,
    };

    private static CollectionDefinition Dynamic(string id, string name, string? parent, string? description, string match, params CollectionRule[] rules) => new()
    {
        Id = id.StartsWith(Prefix, StringComparison.Ordinal) ? id : Prefix + id,
        Name = name,
        Parent = parent is null ? null : Prefix + parent,
        Description = description,
        Kind = CollectionKinds.Dynamic,
        Match = match,
        Rules = [.. rules],
        BuiltIn = true,
    };

    private static CollectionRule Rule(string field, string op, string? value = null) => new() { Field = field, Operator = op, Value = value };

    private static CollectionRule Group(string match, params CollectionRule[] rules) =>
        new() { Field = InventoryFields.Group, Match = match, Rules = [.. rules] };
}

/// <summary>Checks a collection before it's saved, so a mistake shows in the editor rather than as an empty collection.</summary>
public static class CollectionValidator
{
    public static IReadOnlyList<string> Validate(CollectionDefinition collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(collection.Name))
        {
            problems.Add("Give the collection a name.");
        }
        if (collection.Kind is not (CollectionKinds.Dynamic or CollectionKinds.Static or CollectionKinds.Folder))
        {
            problems.Add($"'{collection.Kind}' isn't a kind of collection. Use Dynamic, Static or Folder.");
        }
        if (collection.Kind == CollectionKinds.Dynamic)
        {
            if (collection.Rules.Count == 0)
            {
                problems.Add("Add at least one rule.");
            }
            foreach (var rule in collection.Rules)
            {
                Check(rule, problems);
            }
        }
        return problems;
    }

    private static void Check(CollectionRule rule, List<string> problems)
    {
        if (rule.IsGroup)
        {
            if (rule.Rules is not { Count: > 0 })
            {
                problems.Add("A group of rules is empty.");
            }
            foreach (var r in rule.Rules ?? [])
            {
                Check(r, problems);
            }
            return;
        }
        if (InventoryFields.Find(rule.Field) is not { } field)
        {
            problems.Add($"'{rule.Field}' isn't a field collections can use.");
            return;
        }
        if (!Operators.For(field.Type).Contains(rule.Operator, StringComparer.OrdinalIgnoreCase))
        {
            problems.Add($"{field.Label}: '{Operators.Labels.GetValueOrDefault(rule.Operator, rule.Operator)}' can't be used here.");
            return;
        }
        if (Operators.TakesNoValue(rule.Operator))
        {
            return;
        }
        var value = rule.Value?.Trim();
        if (string.IsNullOrEmpty(value) && field.Type != FieldTypes.Text && field.Type != FieldTypes.List)
        {
            problems.Add($"{field.Label}: enter a value.");
            return;
        }
        switch (field.Type)
        {
            case FieldTypes.Number when !double.TryParse(value?.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                                        && !double.TryParse(value?.TrimEnd('%'), NumberStyles.Float, CultureInfo.CurrentCulture, out _):
                problems.Add($"{field.Label}: '{value}' isn't a number.");
                break;
            case FieldTypes.Date when rule.Operator is Operators.OlderThanDays or Operators.WithinDays &&
                                      !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _):
                problems.Add($"{field.Label}: '{value}' isn't a number of days.");
                break;
            case FieldTypes.Date when rule.Operator is Operators.Before or Operators.After &&
                                      !DateTimeOffset.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out _) &&
                                      !DateTimeOffset.TryParse(value, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out _):
                problems.Add($"{field.Label}: '{value}' isn't a date. Write it as 2025-01-31.");
                break;
            case FieldTypes.Application when rule.VersionOperator is { } vo && !string.IsNullOrWhiteSpace(rule.Version) &&
                                             !Operators.VersionOperators.Contains(vo, StringComparer.OrdinalIgnoreCase):
                problems.Add($"{field.Label}: '{vo}' can't compare versions.");
                break;
        }
    }
}
