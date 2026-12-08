using OpenDeploy.Core.Import;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Core.Tests;

public sealed class PackageImportTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly PackageRepository _packages;
    private readonly GroupRepository _groups;

    public PackageImportTests()
    {
        _packages = new PackageRepository(_dir.Combine("Packages"));
        _groups = new GroupRepository(_dir.Combine("Groups"));
        Directory.CreateDirectory(_dir.Combine("share"));
        File.WriteAllText(_dir.Combine("share", "a.msi"), "a");
        File.WriteAllText(_dir.Combine("share", "a.cab"), "cab");
    }

    public void Dispose() => _dir.Dispose();

    private ImportItem Item(string name, string? file = null, string? nested = null)
    {
        var def = new PackageDefinition { Name = name };
        def.Steps.Add(new PackageStep { Name = "Install", Type = StepTypes.Install, File = file ?? _dir.Combine("share", "a.msi") });
        if (nested is not null)
        {
            def.Steps.Add(new PackageStep { Name = "Then", Type = StepTypes.Nested, Package = nested });
        }
        return new ImportItem(def);
    }

    private static PackageGroup Group(string name, params string[] packages) => new() { Name = name, Packages = [.. packages] };

    private ImportOutcome Import(ImportOptions options, params ImportItem[] items) =>
        PackageImport.Apply(_packages, _groups, items, [Group("Folder", [.. items.Select(i => i.Definition.Name)])], options);

    [Fact]
    public void Imports_packages_and_their_folder_as_a_group()
    {
        var outcome = Import(new ImportOptions(), Item("A"), Item("B", nested: "A"));

        Assert.Equal(new[] { "A", "B" }, outcome.Imported);
        Assert.Empty(outcome.Problems);
        Assert.Equal(new[] { "A", "B" }, _groups.Get("Folder").Packages);
        Assert.Equal(_dir.Combine("share", "a.msi"), _packages.Get("A").Definition.Steps[0].File);   // left where it is
        Assert.Empty(new PackageValidator(_packages).Validate(_packages.Get("B")));
    }

    [Fact]
    public void Skips_replaces_or_keeps_both_when_a_name_is_taken()
    {
        Import(new ImportOptions(), Item("A"));

        var skipped = Import(new ImportOptions { IfExists = IfExists.Skip }, Item("A"));
        Assert.Equal(new[] { "A", "folder Folder" }, skipped.Skipped);

        var both = Import(new ImportOptions { IfExists = IfExists.KeepBoth }, Item("A"), Item("B", nested: "A"));
        Assert.Equal(new[] { "A (2)", "B" }, both.Imported);
        Assert.Equal("A (2)", _packages.Get("B").Definition.Steps[1].Package);   // follows the rename
        Assert.Equal(new[] { "Folder (2)" }, both.Groups);

        var replaced = Import(new ImportOptions { IfExists = IfExists.Replace }, Item("A", file: _dir.Combine("share", "a.cab")));
        Assert.Equal(new[] { "A" }, replaced.Imported);
        Assert.EndsWith("a.cab", _packages.Get("A").Definition.Steps[0].File, StringComparison.Ordinal);
        Assert.Equal(new[] { "A" }, _groups.Get("Folder").Packages);
        Assert.Equal(3, _packages.List().Count);
    }

    [Fact]
    public void Imports_only_the_chosen_packages()
    {
        var outcome = Import(new ImportOptions { Only = ["b"] }, Item("A"), Item("B"));
        Assert.Equal(new[] { "B" }, outcome.Imported);
        Assert.Equal(new[] { "B" }, _groups.Get("Folder").Packages);
    }

    [Fact]
    public void Copies_outside_installers_in_when_asked()
    {
        var withFolder = Item("Folder copy");
        withFolder.Definition.Steps[0].IncludeFolder = true;
        var outcome = Import(new ImportOptions { CopyOutsideFiles = true }, Item("A"), withFolder, Item("Gone", file: _dir.Combine("share", "gone.msi")));

        var a = _packages.Get("A");
        Assert.Equal("a.msi", a.Definition.Steps[0].File);
        Assert.Equal("a", File.ReadAllText(Path.Combine(a.FilesPath, "a.msi")));

        var folder = _packages.Get("Folder copy");
        Assert.False(folder.Definition.Steps[0].IncludeFolder);
        Assert.True(File.Exists(Path.Combine(folder.FilesPath, "a.cab")));

        var problem = Assert.Single(outcome.Problems);
        Assert.Contains("gone.msi", problem, StringComparison.Ordinal);
        Assert.Equal(3, outcome.Imported.Count);   // still imported, used from where it is
    }

    [Fact]
    public void Lists_outside_files_the_server_cant_see()
    {
        var def = Item("A", file: _dir.Combine("share", "gone.msi")).Definition;
        def.Steps.Add(new PackageStep { Type = StepTypes.FileCopy, Source = _dir.Combine("share"), Destination = @"C:\X" });
        Assert.Equal(2, OutsideFiles.Of(def).Count);
        Assert.Equal(new[] { _dir.Combine("share", "gone.msi") }, OutsideFiles.Missing(def));
    }
}
