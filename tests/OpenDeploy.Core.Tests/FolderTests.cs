using OpenDeploy.Core.Import;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Core.Tests;

/// <summary>Package folders: each package in one place, folders inside folders, moving things around.</summary>
public sealed class FolderTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly GroupRepository _folders;

    public FolderTests() => _folders = new GroupRepository(_dir.Combine("Groups"));

    public void Dispose() => _dir.Dispose();

    private PackageGroup Save(string name, string? parent = null, params string[] packages) =>
        _folders.Save(new PackageGroup { Name = name, Parent = parent, Packages = [.. packages] });

    private List<string> In(string name) => _folders.Get(name).Packages;

    [Fact]
    public void A_folder_can_be_empty_or_hold_only_folders()
    {
        Save("Classroom");
        Save("Science", "Classroom", "Logger Pro");
        Assert.Empty(In("Classroom"));
        Assert.Equal("Classroom", _folders.Get("Science").Parent);
        Assert.Contains("Parent: 'Classroom'", File.ReadAllText(_dir.Combine("Groups", "Science.yaml")), StringComparison.Ordinal);
    }

    [Fact]
    public void A_package_lives_in_one_folder()
    {
        Save("Browsers", null, "Google Chrome", "Mozilla Firefox");
        Save("New starter PC", null, "Google Chrome", "Microsoft Teams");
        Assert.Equal(new[] { "Mozilla Firefox" }, In("Browsers"));
        Assert.Equal(new[] { "Google Chrome", "Microsoft Teams" }, In("New starter PC"));
        Assert.Equal("New starter PC", _folders.FolderOf("google chrome")?.Name);
        Assert.Null(_folders.FolderOf("Scratch"));
    }

    [Fact]
    public void Deploying_a_folder_runs_its_folders_then_its_packages_top_to_bottom()
    {
        Save("Classroom", null, "Audacity", "GIMP");
        Save("Science", "Classroom", "Logger Pro", "Stellarium");
        Save("Art", "Classroom", "Krita");
        Save("Labs", "Science", "PhET");
        Assert.Equal(new[] { "Krita", "PhET", "Logger Pro", "Stellarium", "Audacity", "GIMP" }, _folders.PackagesIn("classroom"));
    }

    [Fact]
    public void Moves_packages_into_a_folder_at_a_place()
    {
        Save("Browsers", null, "Google Chrome", "Mozilla Firefox");
        Save("Utilities", null, "7-Zip", "Notepad++");

        _folders.Move(["7-Zip"], [], "Browsers", before: "Mozilla Firefox");
        Assert.Equal(new[] { "Google Chrome", "7-Zip", "Mozilla Firefox" }, In("Browsers"));
        Assert.Equal(new[] { "Notepad++" }, In("Utilities"));

        // Reordering within a folder.
        _folders.Move(["Mozilla Firefox"], [], "Browsers", before: "Google Chrome");
        Assert.Equal(new[] { "Mozilla Firefox", "Google Chrome", "7-Zip" }, In("Browsers"));

        // To the end, and to the top level.
        _folders.Move(["Mozilla Firefox"], [], "Browsers");
        Assert.Equal(new[] { "Google Chrome", "7-Zip", "Mozilla Firefox" }, In("Browsers"));
        _folders.Move(["7-Zip"], [], null);
        Assert.Null(_folders.FolderOf("7-Zip"));
    }

    [Fact]
    public void Moves_folders_but_never_into_themselves()
    {
        Save("Classroom");
        Save("Science", "Classroom");
        Save("Labs", "Science");
        Save("Staff");

        _folders.Move([], ["Science"], "Staff");
        Assert.Equal("Staff", _folders.Get("Science").Parent);
        Assert.Equal("Science", _folders.Get("Labs").Parent);

        Assert.Throws<ArgumentException>(() => _folders.Move([], ["Science"], "Labs"));
        Assert.Throws<ArgumentException>(() => _folders.Move([], ["Science"], "Science"));
        Assert.Throws<ArgumentException>(() => _folders.Save(new PackageGroup { Name = "Science", Parent = "Labs" }, "Science"));

        _folders.Move([], ["Science"], null);
        Assert.Null(_folders.Get("Science").Parent);
    }

    [Fact]
    public void Renaming_a_folder_keeps_the_folders_inside_it()
    {
        Save("Classroom", null, "Audacity");
        Save("Science", "Classroom");
        _folders.Save(new PackageGroup { Name = "Teaching", Packages = ["Audacity"] }, "Classroom");
        Assert.Null(_folders.Find("Classroom"));
        Assert.Equal("Teaching", _folders.Get("Science").Parent);
        Assert.Single(Directory.GetFiles(_dir.Combine("Groups"), "*.yaml"), f => f.EndsWith("Teaching.yaml", StringComparison.Ordinal));
    }

    [Fact]
    public void Deleting_a_folder_moves_what_was_in_it_up_a_level()
    {
        Save("Classroom", null, "Audacity");
        Save("Science", "Classroom", "Logger Pro");
        Save("Labs", "Science");

        _folders.Delete("Science");

        Assert.Equal(new[] { "Audacity", "Logger Pro" }, In("Classroom"));
        Assert.Equal("Classroom", _folders.Get("Labs").Parent);

        _folders.Delete("Classroom");
        Assert.Null(_folders.Get("Labs").Parent);
        Assert.Null(_folders.FolderOf("Logger Pro"));    // now at the top level; nothing is deleted
    }

    [Fact]
    public void A_deleted_or_renamed_package_leaves_or_follows_its_folder()
    {
        Save("Browsers", null, "Google Chrome", "Mozilla Firefox");
        _folders.RenamePackage("Google Chrome", "Chrome");
        _folders.RemovePackage("Mozilla Firefox");
        Assert.Equal(new[] { "Chrome" }, In("Browsers"));
    }

    [Fact]
    public void Names_are_unique_and_plain()
    {
        Save("Browsers");
        Assert.Throws<ArgumentException>(() => Save("browsers"));
        Assert.Throws<ArgumentException>(() => Save("A\\B"));
        Assert.Throws<ArgumentException>(() => Save("Lost", "Nowhere"));
    }

    [Fact]
    public void A_missing_parent_or_a_loop_puts_a_folder_at_the_top_level()
    {
        Directory.CreateDirectory(_dir.Combine("Groups"));
        File.WriteAllText(_dir.Combine("Groups", "A.yaml"), "Name: A\nParent: B\nPackages: []\n");
        File.WriteAllText(_dir.Combine("Groups", "B.yaml"), "Name: B\nParent: A\nPackages: []\n");
        File.WriteAllText(_dir.Combine("Groups", "C.yaml"), "Name: C\nParent: Gone\nPackages: []\n");
        var all = _folders.List();
        Assert.Null(all.Single(f => f.Name == "C").Parent);
        Assert.Contains(all, f => f.Parent is null && f.Name is "A" or "B");
    }

    [Fact]
    public void Groups_that_shared_a_package_keep_it_in_the_first()
    {
        // Written by an older version, where groups could share packages.
        Directory.CreateDirectory(_dir.Combine("Groups"));
        File.WriteAllText(_dir.Combine("Groups", "Browsers.yaml"), "Name: Browsers\nPackages: [Google Chrome, Mozilla Firefox]\n");
        File.WriteAllText(_dir.Combine("Groups", "New starter PC.yaml"), "Name: New starter PC\nPackages: [Google Chrome, Microsoft Teams]\n");
        File.WriteAllText(_dir.Combine("Groups", "Exam room.yaml"), "Name: Exam room\nPackages: [Google Chrome]\n");

        var notes = _folders.MakeFoldersExclusive();

        Assert.Equal(new[] { "Google Chrome: kept in Browsers, taken out of Exam room, New starter PC" }, notes);
        Assert.Equal(new[] { "Google Chrome", "Mozilla Firefox" }, In("Browsers"));
        Assert.Equal(new[] { "Microsoft Teams" }, In("New starter PC"));
        Assert.Empty(In("Exam room"));
        Assert.Empty(_folders.MakeFoldersExclusive());   // only once
    }

    [Fact]
    public void PDQ_folders_inside_folders_come_across_as_they_were()
    {
        PdqPackage P(string name, string? folder, int order = 0) =>
            new(new PackageDefinition { Name = name }, folder, order, [], []);
        var export = new PdqExport(
        [
            P("Chrome", "Browsers"),
            P("Word add-in", "Office\\Add-ins"),
            P("Office", "Office", 2),
            P("Visio", "Office", 1),
            P("HP driver", "Office\\Drivers"),
            P("Konica driver", "Printers\\Drivers"),
            P("Loose", null),
        ], []);

        var folders = export.Groups();

        Assert.Equal(new[] { "Browsers", "Office", "Add-ins", "Drivers", "Printers", "Drivers (2)" }, folders.Select(f => f.Name));
        Assert.Equal(new[] { "Visio", "Office" }, folders.Single(f => f.Name == "Office").Packages);
        Assert.Equal("Office", folders.Single(f => f.Name == "Add-ins").Parent);
        Assert.Equal("Printers", folders.Single(f => f.Name == "Drivers (2)").Parent);
        Assert.Empty(folders.Single(f => f.Name == "Printers").Packages);
    }

    [Fact]
    public void Imported_folders_keep_their_parents_even_when_renamed()
    {
        var packages = new PackageRepository(_dir.Combine("Packages"));
        Save("Drivers");   // already here
        var items = new[] { "HP driver", "Konica driver" }.Select(n => new ImportItem(new PackageDefinition { Name = n, Steps = [new PackageStep { Type = StepTypes.Command, Command = "echo" }] }, null)).ToList();
        var outcome = PackageImport.Apply(packages, _folders, items,
        [
            new PackageGroup { Name = "Printers" },
            new PackageGroup { Name = "Drivers", Parent = "Printers", Packages = ["HP driver", "Konica driver"] },
        ], new ImportOptions { IfExists = IfExists.KeepBoth });

        Assert.Equal(new[] { "Printers", "Drivers (2)" }, outcome.Groups);
        Assert.Equal("Printers", _folders.Get("Drivers (2)").Parent);
        Assert.Equal(new[] { "HP driver", "Konica driver" }, In("Drivers (2)"));
    }
}
