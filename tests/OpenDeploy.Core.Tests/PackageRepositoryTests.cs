using OpenDeploy.Core.Packages;

namespace OpenDeploy.Core.Tests;

public sealed class PackageRepositoryTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly PackageRepository _repo;

    public PackageRepositoryTests()
    {
        _repo = new PackageRepository(_dir.Path);
    }

    public void Dispose() => _dir.Dispose();

    private StoredPackage Add(string name, params PackageStep[] steps)
    {
        var p = _repo.Create(name);
        p.Definition.Steps.AddRange(steps);
        return PackageRepository.Save(p.Directory, p.Definition);
    }

    private static PackageStep Install(string file) => new() { Name = "Install", Type = StepTypes.Install, File = file };

    private static PackageStep Nested(string package, params Condition[] conditions) =>
        new() { Name = "Run " + package, Type = StepTypes.Nested, Package = package, Conditions = [.. conditions] };

    [Fact]
    public void Creates_finds_and_lists_packages()
    {
        _repo.Create("Zebra");
        _repo.Create("Apple: Tools");
        Assert.Equal(new[] { "Apple: Tools", "Zebra" }, _repo.List().Select(p => p.Name));
        Assert.NotNull(_repo.Find("Apple: Tools"));                     // by name
        Assert.NotNull(_repo.Find(_repo.FolderFor("Zebra")));            // by folder
        Assert.Null(_repo.Find("Missing"));
        Assert.Throws<PackageNotFoundException>(() => _repo.Get("Missing"));
        Assert.Throws<InvalidOperationException>(() => _repo.Create("Zebra"));
    }

    [Fact]
    public void Reports_unreadable_packages_without_failing_the_list()
    {
        _repo.Create("Good");
        var bad = Path.Combine(_dir.Path, "Bad");
        Directory.CreateDirectory(bad);
        File.WriteAllText(Path.Combine(bad, "package.yaml"), "Name: [unclosed");
        var list = _repo.List(out var broken);
        Assert.Single(list);
        Assert.Equal(bad, Assert.Single(broken).Directory);
    }

    [Fact]
    public void Valid_package_has_no_issues()
    {
        var p = Add("App", Install("setup.msi"));
        File.WriteAllText(Path.Combine(p.FilesPath, "setup.msi"), "x");
        Assert.Empty(new PackageValidator(_repo).Validate(p));
    }

    [Fact]
    public void Validation_finds_problems()
    {
        var p = Add("App",
            Install("missing.msi"),
            new PackageStep { Name = "Odd", Type = "Teleport" },
            new PackageStep { Name = "Cmd", Type = StepTypes.Command },
            new PackageStep
            {
                Name = "Uninstall", Type = StepTypes.Uninstall, Application = ["Old*"],
                Conditions = [new Condition { Type = ConditionTypes.Application, Name = ["X"], State = "OlderThan" }],
            },
            Nested("Nowhere"));
        var issues = new PackageValidator(_repo).Validate(p);
        Assert.Contains(issues, i => i.Contains("missing.msi", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Contains("unknown step type 'Teleport'", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Contains("needs a Command", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Contains("needs a 'Version'", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Contains("'Nowhere' doesn't exist", StringComparison.Ordinal));
        Assert.Equal(5, issues.Count);
    }

    [Fact]
    public void Validation_catches_nested_loops()
    {
        Add("A", Nested("B"));
        Add("B", Nested("A"));
        var issues = new PackageValidator(_repo).Validate(_repo.Get("A"));
        Assert.Contains(issues, i => i.Contains("A -> B -> A", StringComparison.Ordinal));
    }

    [Fact]
    public void Expansion_flattens_nested_packages_and_inherits_conditions()
    {
        var childCondition = new Condition { Type = ConditionTypes.Architecture, Value = ["x64"] };
        var stepCondition = new Condition { Type = ConditionTypes.LoggedOnUser, State = "NotLoggedOn" };
        var child = Add("Child", Install("child.msi"), new PackageStep { Name = "Off", Type = StepTypes.Sleep, Enabled = false });
        child.Definition.Conditions.Add(childCondition);
        PackageRepository.Save(child.Directory, child.Definition);

        var parent = Add("Parent",
            new PackageStep { Name = "Before", Type = StepTypes.Command, Command = "echo 1" },
            Nested("Child", stepCondition),
            new PackageStep { Name = "After", Type = StepTypes.Reboot });

        var expanded = new PackageExpander(_repo).Expand(parent);
        Assert.Equal(new[] { "Before", "Install", "After" }, expanded.Steps.Select(s => s.Step.Name));
        Assert.Equal(new[] { 0, 1, 2 }, expanded.Steps.Select(s => s.Index));
        Assert.Equal(2, expanded.FileSources.Count);
        var nested = expanded.Steps[1];
        Assert.Equal("Child", nested.PackageName);
        Assert.Equal(1, nested.FilesIndex);
        Assert.Equal(new[] { ConditionTypes.LoggedOnUser, ConditionTypes.Architecture }, nested.Conditions.Select(c => c.Type));
        Assert.Empty(expanded.Steps[0].Conditions);
    }
}
