using OpenDeploy.Core.Inventory;
using OpenDeploy.Core.Packages;
using OpenDeploy.Protocol;

namespace OpenDeploy.Core.Tests;

internal static class Reports
{
    public static InventoryReport Make(string computer, Action<InventoryReport>? change = null)
    {
        var r = new InventoryReport
        {
            Computer = computer,
            Scanned = DateTimeOffset.Now,
            Scanners = [.. Scanners.All],
            Os = new OsDetails { Name = "Windows 11 Pro", Version = "10.0.22631.4460", Release = "23H2", Build = 22631, ProductType = "Workstation" },
            System = new SystemInfo { Manufacturer = "Dell Inc.", Model = "Latitude 5440", Chassis = "Laptop", MemoryBytes = 16L << 30, Processor = "Intel i5" },
            Software =
            [
                new SoftwareItem { Name = "Google Chrome", Version = "131.0.6778.86" },
                new SoftwareItem { Name = "7-Zip 24.08 (x64)", Version = "24.08" },
            ],
            Hotfixes = [new HotfixItem { Id = "KB5044284" }],
            Disks = [new DiskItem { Drive = "C:", SizeBytes = 256L << 30, FreeBytes = 100L << 30, BitLocker = "On" }],
            Network = [new NetworkAdapter { Name = "Ethernet", MacAddress = "00-11-22-33-44-55", Addresses = ["10.0.0.21"] }],
            Security = new SecurityInfo { TpmPresent = true, TpmVersion = "2.0", SecureBoot = true, AntivirusEnabled = true, AntivirusUpdated = DateTimeOffset.Now, FirewallOn = true },
            LocalAdministrators = [@"PC\Administrator"],
        };
        change?.Invoke(r);
        return r;
    }
}

public sealed class InventoryDatabaseTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly InventoryDatabase _db;
    private readonly DateTimeOffset _now = new(2025, 3, 1, 9, 0, 0, TimeSpan.Zero);

    public InventoryDatabaseTests()
    {
        _db = new InventoryDatabase(_dir.Combine("Inventory.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void Computers_are_added_once_whatever_the_case()
    {
        Assert.Equal(["PC01", "PC02"], _db.Add(["PC01", "pc01", " PC02 ", ""], "Manual", _now));
        Assert.Equal(["PC03"], _db.Add(["pc02", "PC03"], "Active Directory", _now));

        var all = _db.Computers();
        Assert.Equal(["PC01", "PC02", "PC03"], all.Select(c => c.Name));
        Assert.Equal("Active Directory", all[2].Source);
        Assert.Null(all[0].Online);
        Assert.Null(all[0].LastScan);
        Assert.Throws<ArgumentException>(() => _db.Add([@"\\PC04"], "Manual", _now));
    }

    [Fact]
    public void A_scan_is_saved_with_its_facts_and_changes_after_the_first()
    {
        _db.Add(["PC01"], "Manual", _now);
        Assert.Empty(_db.SaveScan("PC01", Reports.Make("PC01"), _now));

        var later = _now.AddDays(1);
        var changes = _db.SaveScan("pc01", Reports.Make("PC01", r =>
        {
            r.Software[0].Version = "132.0.6834.83";
            r.Software.RemoveAt(1);
            r.Software.Add(new SoftwareItem { Name = "Notepad++ (64-bit x64)", Version = "8.7.1" });
            r.Hotfixes.Add(new HotfixItem { Id = "KB5046617", Description = "Security Update" });
            r.LocalAdministrators.Add(@"SCHOOL\jsmith");
        }), later);

        Assert.Contains(new InventoryChange(ChangeKinds.Updated, "Google Chrome", "131.0.6778.86 → 132.0.6834.83"), changes);
        Assert.Contains(new InventoryChange(ChangeKinds.Removed, "7-Zip 24.08 (x64)", "24.08"), changes);
        Assert.Contains(new InventoryChange(ChangeKinds.Installed, "Notepad++ (64-bit x64)", "8.7.1"), changes);
        Assert.Contains(new InventoryChange(ChangeKinds.Hotfix, "KB5046617", "Security Update"), changes);
        Assert.Contains(new InventoryChange(ChangeKinds.Administrators, @"SCHOOL\jsmith", "Became a local administrator"), changes);

        var pc = _db.Computer("PC01")!;
        Assert.Equal(later, pc.LastScan);
        Assert.True(pc.Online);
        Assert.Equal(ScanStatuses.Success, pc.ScanStatus);
        Assert.Equal("Latitude 5440", pc.Facts!.Model);
        Assert.Equal("On", pc.Facts.SystemDriveBitLocker);
        Assert.Equal(["10.0.0.21"], pc.Facts.IpAddresses);
        Assert.Equal("132.0.6834.83", _db.Report("PC01")!.Software.Single(s => s.Name == "Google Chrome").Version);

        var history = _db.Changes("PC01", null);
        Assert.Equal(ChangeKinds.Added, history[^1].Kind);   // oldest last
        Assert.Equal(6, history.Count);
        Assert.Equal(5, _db.Changes(null, later).Count);
    }

    [Fact]
    public void A_failed_scanner_keeps_what_the_last_scan_found()
    {
        _db.Add(["PC01"], "Manual", _now);
        _db.SaveScan("PC01", Reports.Make("PC01"), _now);

        var changes = _db.SaveScan("PC01", Reports.Make("PC01", r =>
        {
            r.Software.Clear();
            r.Errors.Add("Software: Access is denied.");
        }), _now.AddHours(1));

        Assert.Empty(changes);
        var pc = _db.Computer("PC01")!;
        Assert.Equal(ScanStatuses.Partial, pc.ScanStatus);
        Assert.Equal("Software: Access is denied.", pc.ScanMessage);
        Assert.Equal(2, pc.Facts!.SoftwareCount);
    }

    [Fact]
    public void Failures_keep_the_last_good_scan()
    {
        _db.Add(["PC01"], "Manual", _now);
        _db.SaveScan("PC01", Reports.Make("PC01"), _now);

        _db.SaveScanFailure("PC01", ScanStatuses.Offline, "Not reachable", _now.AddDays(1));

        var pc = _db.Computer("PC01")!;
        Assert.False(pc.Online);
        Assert.Equal(_now, pc.LastScan);
        Assert.Equal(_now.AddDays(1), pc.LastAttempt);
        Assert.Equal(ScanStatuses.Offline, pc.ScanStatus);
        Assert.NotNull(pc.Facts);
    }

    [Fact]
    public void Software_is_summarised_across_computers()
    {
        _db.Add(["PC01", "PC02"], "Manual", _now);
        _db.SaveScan("PC01", Reports.Make("PC01"), _now);
        _db.SaveScan("PC02", Reports.Make("PC02", r => r.Software[0].Version = "130.0.1"), _now);

        var chrome = _db.Software("chrome").Single();
        Assert.Equal(2, chrome.Computers);
        Assert.Equal(["131.0.6778.86", "130.0.1"], chrome.Versions);
        Assert.Equal(2, _db.Software(null).Count);
        Assert.Equal(["PC02"], _db.Installs("Google Chrome", "130.0.1").Select(i => i.Computer));
    }

    [Fact]
    public void Removing_a_computer_removes_its_programs()
    {
        _db.Add(["PC01"], "Manual", _now);
        _db.SaveScan("PC01", Reports.Make("PC01"), _now);

        Assert.Equal(1, _db.Remove(["pc01"]));

        Assert.Empty(_db.Computers());
        Assert.Empty(_db.Software(null));
    }

    [Fact]
    public void Collections_and_settings_are_kept()
    {
        _db.SaveCollection(new CollectionDefinition { Id = "f", Name = "Labs", Kind = CollectionKinds.Folder });
        _db.SaveCollection(new CollectionDefinition { Id = "a", Name = "Lab A", Parent = "f", Kind = CollectionKinds.Static, Computers = ["PC01"] });
        _db.SetSetting("test", new List<string> { "x" });

        Assert.Equal(["Lab A", "Labs"], _db.Collections().Select(c => c.Name));
        Assert.True(_db.DeleteCollection("f"));
        Assert.Null(_db.Collections().Single().Parent);
        Assert.Equal(["x"], _db.GetSetting<List<string>>("test"));

        // Kept on disk: open it again.
        _db.Dispose();
        using var again = new InventoryDatabase(_dir.Combine("Inventory.db"));
        Assert.Equal("Lab A", again.Collections().Single().Name);
    }
}

public sealed class CollectionTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly InventoryDatabase _db;
    private readonly DateTimeOffset _now = DateTimeOffset.Now;

    public CollectionTests()
    {
        _db = new InventoryDatabase(_dir.Combine("Inventory.db"));
        _db.Add(["LAPTOP1", "LAPTOP2", "DESK1", "NEW1"], "Manual", _now);
        _db.SaveScan("LAPTOP1", Reports.Make("LAPTOP1"), _now);
        _db.SaveScan("LAPTOP2", Reports.Make("LAPTOP2", r =>
        {
            r.Software[0].Version = "120.0.1";
            r.Disks[0].FreeBytes = 10L << 30;
            r.Disks[0].BitLocker = "Off";
            r.System.MemoryBytes = 8L << 30;
        }), _now);
        _db.SaveScan("DESK1", Reports.Make("DESK1", r =>
        {
            r.System.Chassis = "Desktop";
            r.Os = new OsDetails { Name = "Windows 10 Pro", Version = "10.0.19045.5131", Build = 19045, ProductType = "Workstation" };
            r.Software.RemoveAt(0);
            r.Hotfixes.Clear();
        }), _now);
        _db.SetOnline("DESK1", false, _now);
    }

    public void Dispose()
    {
        _db.Dispose();
        _dir.Dispose();
    }

    private static readonly VersionCheckedPackage[] Packages = [new("Chrome", ["Google Chrome*"], "131.0.6778.86")];

    private CollectionEvaluator Evaluator(params CollectionDefinition[] extra) =>
        new(_db.Subjects(), [.. BuiltInCollections.Create(Packages), .. extra], _now, Packages);

    private static CollectionDefinition Rules(string match, params CollectionRule[] rules) =>
        new() { Id = "t", Name = "Test", Match = match, Rules = [.. rules] };

    private static CollectionRule Rule(string field, string op, string? value = null) => new() { Field = field, Operator = op, Value = value };

    private string[] Preview(params CollectionRule[] rules) => [.. Evaluator().Preview(Rules(RuleMatch.All, rules)).Order(StringComparer.OrdinalIgnoreCase)];

    [Fact]
    public void Text_number_and_bool_rules()
    {
        Assert.Equal(["LAPTOP1", "LAPTOP2"], Preview(Rule("Chassis", Operators.Is, "laptop")));
        Assert.Equal(["DESK1"], Preview(Rule("OsName", Operators.Like, "Windows 10*")));
        Assert.Equal(["LAPTOP2"], Preview(Rule("Memory", Operators.LessThan, "12")));
        Assert.Equal(["LAPTOP2"], Preview(Rule("SystemDriveFree", Operators.AtMost, "10")));
        Assert.Equal(["DESK1"], Preview(Rule("Online", Operators.IsFalse)));
        Assert.Equal(["NEW1"], Preview(Rule("LastScan", Operators.IsEmpty)));
        Assert.Equal(["DESK1", "LAPTOP1", "LAPTOP2"], Preview(Rule("IpAddress", Operators.StartsWith, "10.0.")));
        Assert.Equal(["NEW1"], Preview(Rule("IpAddress", Operators.NotEquals, "10.0.0.21")));
        Assert.Equal(["DESK1"], Preview(Rule("WindowsRelease", Operators.Is, "Windows 10")));
        Assert.Equal(["DESK1"], Preview(Rule("OsVersion", Operators.LessThan, "10.0.22000")));
    }

    [Fact]
    public void Application_and_hotfix_rules_skip_computers_never_scanned()
    {
        Assert.Equal(["LAPTOP1", "LAPTOP2"], Preview(Rule(InventoryFields.Application, Operators.Installed, "google chrome")));
        Assert.Equal(["DESK1"], Preview(Rule(InventoryFields.Application, Operators.NotInstalled, "Google Chrome")));
        Assert.Equal(["LAPTOP2"], Preview(new CollectionRule
        {
            Field = InventoryFields.Application, Operator = Operators.Installed, Value = "Google*", VersionOperator = Operators.LessThan, Version = "131",
        }));
        Assert.Equal(["DESK1"], Preview(Rule(InventoryFields.Hotfix, Operators.NotInstalled, "5044284")));
    }

    [Fact]
    public void Any_groups_and_collections_in_rules()
    {
        var evaluator = Evaluator(
            new CollectionDefinition { Id = "lab", Name = "Lab", Kind = CollectionKinds.Static, Computers = ["LAPTOP1", "DESK1", "GONE"] });
        var c = Rules(RuleMatch.All,
            Rule(InventoryFields.Collection, Operators.InCollection, "Lab"),
            new CollectionRule { Field = InventoryFields.Group, Match = RuleMatch.Any, Rules = [Rule("Online", Operators.IsFalse), Rule("Memory", Operators.AtLeast, "16")] });

        Assert.Equal(["DESK1", "LAPTOP1"], evaluator.Preview(c).Order());
        Assert.Equal(["DESK1", "LAPTOP1"], evaluator.Members("lab").Order());
    }

    [Fact]
    public void Built_in_collections()
    {
        var e = Evaluator();
        Assert.Equal(4, e.Members(BuiltInCollections.AllComputers).Count);
        Assert.Equal(["LAPTOP2"], e.Members("builtin:outdated-chrome"));
        Assert.Equal("Chrome", e.Find("builtin:outdated-chrome")!.Package);
        Assert.Equal(["LAPTOP2"], e.Members("builtin:bitlocker-off"));
        Assert.Equal(["LAPTOP2"], e.Members("builtin:low-disk"));
        Assert.Equal(["NEW1"], e.Members("builtin:never-scanned"));
        Assert.Equal(["DESK1"], e.Members("builtin:windows-windows10"));
        Assert.Equal(["LAPTOP1", "LAPTOP2"], e.Members("builtin:windows-windows11").Order());
        Assert.Equal(["DESK1", "LAPTOP1", "LAPTOP2"], e.Members("builtin:windows").Order());   // a folder holds its collections' computers
        Assert.Equal(["LAPTOP2"], e.Members("builtin:outdated"));
        Assert.Empty(e.Members("builtin:antivirus"));   // never-scanned computers aren't counted as unprotected
    }

    [Fact]
    public void A_collection_that_depends_on_itself_is_an_error()
    {
        var a = new CollectionDefinition { Id = "a", Name = "A", Rules = [Rule(InventoryFields.Collection, Operators.InCollection, "B")] };
        var b = new CollectionDefinition { Id = "b", Name = "B", Rules = [Rule(InventoryFields.Collection, Operators.NotInCollection, "A")] };
        var ex = Assert.Throws<InvalidOperationException>(() => Evaluator(a, b).Members("a"));
        Assert.Contains("depends on itself", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validation_explains_mistakes()
    {
        Assert.Equal(["Give the collection a name.", "Add at least one rule."], CollectionValidator.Validate(new CollectionDefinition()));
        var problems = CollectionValidator.Validate(Rules(RuleMatch.All,
            Rule("Nope", Operators.Is, "x"),
            Rule("Memory", Operators.LessThan, "lots"),
            Rule("Online", Operators.Contains, "x"),
            Rule("LastScan", Operators.OlderThanDays, "a week"),
            Rule(InventoryFields.Application, Operators.Installed)));
        Assert.Equal(
        [
            "'Nope' isn't a field collections can use.",
            "Memory: 'lots' isn't a number.",
            "Online: 'contains' can't be used here.",
            "Last scanned: 'a week' isn't a number of days.",
            "Program: enter a value.",
        ], problems);
        Assert.Empty(CollectionValidator.Validate(Rules(RuleMatch.All, Rule("Online", Operators.IsTrue))));
    }

    [Fact]
    public void Packages_with_a_version_check_get_an_outdated_collection()
    {
        using var dir = new TempDir();
        var repo = new PackageRepository(dir.Path);
        var chrome = repo.Create("Chrome");
        chrome.Definition.Conditions.Add(new Condition { Type = ConditionTypes.Application, Name = ["Google Chrome"], State = "NotInstalledOrOlder", Version = "131.0" });
        PackageRepository.Save(chrome.Directory, chrome.Definition);
        repo.Create("Script only");

        var found = BuiltInCollections.VersionChecked(repo.List());

        var p = Assert.Single(found);
        Assert.Equal(("Chrome", "131.0"), (p.Package, p.Version));
        Assert.Equal(["Google Chrome"], p.Patterns);
    }

    [Fact]
    public void Outdated_software_is_matched_to_the_package_that_installs_it()
    {
        var packages = new[] { new VersionCheckedPackage("7-Zip", ["7-Zip*"], "24.09"), new VersionCheckedPackage("Chrome", ["Google Chrome"], "131.0") };
        var found = OutdatedSoftware.Find(
        [
            new InstalledProgram("7-Zip 23.01 (x64)", "23.01", null, null),
            new InstalledProgram("Google Chrome", "131.0.6778.86", null, null),   // newer: fine
            new InstalledProgram("Google Chrome", null, null, @"PC\guest"),         // no version: can't tell
            new InstalledProgram("VLC media player", "3.0.1", null, null),          // no package
        ], packages);

        var only = Assert.Single(found);
        Assert.Equal(new OutdatedProgram("7-Zip 23.01 (x64)", "23.01", null, "7-Zip", "24.09"), only);

        // As the package itself decides: the newest copy for the whole computer counts. An old
        // 32-bit entry left behind, or one user's own copy, doesn't make it out of date.
        Assert.Empty(OutdatedSoftware.Find(
        [
            new InstalledProgram("Google Chrome", "131.0.6778.86", null, null),
            new InstalledProgram("Google Chrome", "109.0.5414.120", null, null),
            new InstalledProgram("Google Chrome", "120.0", null, @"SCHOOL\jsmith"),
        ], packages));
        Assert.Empty(OutdatedSoftware.Find([new InstalledProgram("Google Chrome", "100.0", null, @"SCHOOL\jsmith")], packages));
        Assert.Equal("Chrome", OutdatedSoftware.PackageFor("google chrome", packages)?.Package);
        Assert.Null(OutdatedSoftware.PackageFor("Firefox", packages));
    }
}
