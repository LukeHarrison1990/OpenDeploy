using OpenDeploy.Core.Packages;
using OpenDeploy.Protocol;

namespace OpenDeploy.Engine.Tests;

/// <summary>Several packages in one deployment, and saved package groups.</summary>
public sealed class MultiPackageTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly PackageRepository _repo;
    private readonly RunnerFiles _runners;
    private readonly Dictionary<string, FakeRemoteHost> _hosts = new(StringComparer.OrdinalIgnoreCase);

    private static readonly EngineTimings Fast = new()
    {
        PollInterval = TimeSpan.FromMilliseconds(10),
        OfflinePollInterval = TimeSpan.FromMilliseconds(10),
        SettleDelay = TimeSpan.Zero,
        StoppedGrace = TimeSpan.FromSeconds(2),
        GoDownTimeout = TimeSpan.FromSeconds(5),
    };

    public MultiPackageTests()
    {
        _repo = new PackageRepository(_dir.Combine("Packages"));
        Directory.CreateDirectory(_dir.Combine("runners"));
        File.WriteAllText(_dir.Combine("runners", "x64.exe"), "x64 runner");
        _runners = new RunnerFiles(_dir.Combine("runners", "x64.exe"), _dir.Combine("runners", "x64.exe"));
    }

    public void Dispose() => _dir.Dispose();

    private FakeRemoteHost Host(string name)
    {
        if (!_hosts.TryGetValue(name, out var h))
        {
            h = new FakeRemoteHost(name, _dir.Combine("targets"));
            _hosts[name] = h;
        }
        return h;
    }

    private StoredPackage Make(string name, params PackageStep[] steps)
    {
        var p = _repo.Create(name);
        p.Definition.Steps.AddRange(steps);
        PackageRepository.Save(p.Directory, p.Definition);
        return _repo.Get(name);
    }

    private static PackageStep Cmd(string name, string command) => new() { Name = name, Type = StepTypes.Command, Command = command };

    private Task<DeploymentRecord> Deploy(ExpandedPackage package, params string[] targets) =>
        new DeploymentEngine(Host, _runners, Fast).DeployAsync(package, targets, new DeploymentOptions());

    private ExpandedPackage Several(bool continueAfterFailure, string? name, params StoredPackage[] packages) =>
        new PackageExpander(_repo).ExpandMany(packages, name, continueAfterFailure);

    [Fact]
    public async Task Runs_the_packages_in_order_and_records_them_all()
    {
        var a = Make("7-Zip", Cmd("Install 7-Zip", "echo a"));
        var b = Make("Chrome", Cmd("Install Chrome", "echo b1"), Cmd("Pin Chrome", "echo b2"));
        var c = Make("Notepad++", Cmd("Install Notepad++", "echo c"));

        var expanded = Several(false, null, a, b, c);
        Assert.Equal("7-Zip + Chrome + 1 more", expanded.Package.Name);
        var record = await Deploy(expanded, "PC1");

        Assert.Equal("7-Zip + Chrome + 1 more", record.Package);
        Assert.Equal(new[] { "7-Zip", "Chrome", "Notepad++" }, record.Packages);
        var result = Assert.Single(record.Results);
        Assert.Equal(RunStatus.Success, result.Status);
        Assert.Equal(new[] { "7-Zip", "Chrome", "Chrome", "Notepad++" }, result.Steps.Select(s => s.Package));
        Assert.Equal(new[] { 1, 2, 3, 4 }, Ran("PC1"));
    }

    [Fact]
    public async Task Can_stop_at_a_failed_package()
    {
        var a = Make("A", Cmd("A1", "echo boom"), Cmd("A2", "echo a2"));
        var b = Make("B", Cmd("B1", "echo b1"));
        Host("PC1").Processes.ExitCodes["boom"] = 1;

        var record = await Deploy(Several(false, "Starter", a, b), "PC1");

        var result = record.Results[0];
        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Equal("Starter", record.Package);
        Assert.Contains("'A1' of A failed", result.Message, StringComparison.Ordinal);
        Assert.Equal(new[] { 1 }, Ran("PC1"));
    }

    [Fact]
    public async Task Can_carry_on_with_the_next_package()
    {
        var a = Make("A", Cmd("A1", "echo boom"), Cmd("A2", "echo a2"));
        var b = Make("B", Cmd("B1", "echo b1"));
        Host("PC1").Processes.ExitCodes["boom"] = 1;

        var record = await Deploy(Several(true, null, a, b), "PC1");

        var result = record.Results[0];
        Assert.Equal(RunStatus.Failed, result.Status); // still a failure, so it shows up
        Assert.Contains("'A1' of A failed", result.Message, StringComparison.Ordinal);
        Assert.Equal(new[] { StepStatus.Failed, StepStatus.Skipped, StepStatus.Success }, result.Steps.Select(s => s.Status));
        Assert.Contains("earlier step of this package failed", result.Steps[1].Message, StringComparison.Ordinal);
        Assert.Equal(new[] { 1, 3 }, Ran("PC1"));
    }

    [Fact]
    public async Task Carries_on_by_default_and_reports_every_failed_package()
    {
        var a = Make("A", Cmd("A1", "echo boom"));
        var b = Make("B", Cmd("B1", "echo bang"));
        var c = Make("C", Cmd("C1", "echo c"));
        Host("PC1").Processes.ExitCodes["boom"] = 1;
        Host("PC1").Processes.ExitCodes["bang"] = 2;

        var expanded = new PackageExpander(_repo).ExpandMany([a, b, c]);
        Assert.True(expanded.ContinueAfterFailure);
        var result = (await Deploy(expanded, "PC1")).Results[0];

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.StartsWith("2 packages failed. ", result.Message, StringComparison.Ordinal);
        Assert.Contains("'A1' of A failed", result.Message, StringComparison.Ordinal);
        Assert.Contains("'B1' of B failed", result.Message, StringComparison.Ordinal);
        Assert.Equal(new[] { 1, 2, 3 }, Ran("PC1"));
    }

    [Fact]
    public async Task Each_package_keeps_its_own_conditions()
    {
        var servers = _repo.Create("Servers only");
        servers.Definition.Steps.Add(Cmd("S1", "echo s"));
        servers.Definition.Conditions.Add(new Condition { Type = ConditionTypes.OS, ProductType = ["Server"] });
        PackageRepository.Save(servers.Directory, servers.Definition);
        var b = Make("B", Cmd("B1", "echo b1"));

        var record = await Deploy(Several(false, null, _repo.Get("Servers only"), b), "PC1");

        var result = record.Results[0];
        Assert.Equal(RunStatus.Success, result.Status);
        Assert.Equal(new[] { StepStatus.Skipped, StepStatus.Success }, result.Steps.Select(s => s.Status));
        Assert.Equal(new[] { 2 }, Ran("PC1"));
    }

    [Fact]
    public async Task A_failure_before_a_restart_is_remembered_after_it()
    {
        var a = Make("A", Cmd("A1", "echo boom"), Cmd("A2", "echo a2"));
        var b = Make("B", new PackageStep { Name = "Restart", Type = StepTypes.Reboot }, Cmd("B2", "echo b2"));
        Host("PC1").Processes.ExitCodes["boom"] = 1;

        var record = await Deploy(Several(true, null, a, b), "PC1");

        var result = record.Results[0];
        Assert.Equal(2, Host("PC1").RunnerStarts);
        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains("'A1' of A failed", result.Message, StringComparison.Ordinal);
        Assert.Equal(new[] { "A1", "A2", "Restart", "B2" }, result.Steps.Select(s => s.Name));
        Assert.Equal(StepStatus.Success, result.Steps[3].Status);
    }

    [Fact]
    public void One_package_is_deployed_as_itself()
    {
        var a = Make("A", Cmd("A1", "echo a"));
        var expanded = new PackageExpander(_repo).ExpandMany([a]);
        Assert.Same(a, expanded.Package);
        Assert.Equal(new[] { "A" }, expanded.PackageNames);
    }

    [Fact]
    public void Saves_renames_and_deletes_groups()
    {
        Make("7-Zip", Cmd("x", "echo"));
        Make("Chrome", Cmd("x", "echo"));
        var groups = new GroupRepository(_dir.Combine("Groups"));
        Assert.Empty(groups.List());

        groups.Save(new PackageGroup { Name = " New starter: PC ", Packages = ["7-Zip", " Chrome", ""], ContinueAfterFailure = true });
        Assert.True(File.Exists(_dir.Combine("Groups", "New starter_ PC.yaml")));
        var g = Assert.Single(groups.List());
        Assert.Equal(("New starter: PC", true), (g.Name, g.ContinueAfterFailure));
        Assert.Equal(new[] { "7-Zip", "Chrome" }, g.Packages);
        Assert.Empty(GroupRepository.Problems(g, _repo));

        Assert.Contains("already", Assert.Throws<ArgumentException>(() => groups.Save(new PackageGroup { Name = "NEW STARTER: pc", Packages = ["7-Zip"] })).Message,
            StringComparison.Ordinal);
        Assert.Empty(groups.Save(new PackageGroup { Name = "Empty" }).Packages);   // a folder can be empty
        groups.Delete("Empty");

        g.Packages.Add("Gone");
        g.Name = "Starter";
        groups.Save(g, "new starter: pc");
        g = Assert.Single(groups.List());
        Assert.Equal("Starter", g.Name);
        Assert.Equal(new[] { "The package 'Gone' no longer exists." }, GroupRepository.Problems(g, _repo));

        groups.Delete("starter");
        Assert.Empty(groups.List());
        Assert.Throws<GroupNotFoundException>(() => groups.Get("Starter"));
    }

    [Fact]
    public void Reads_a_hand_written_group()
    {
        var g = GroupRepository.Parse("Name: Lab\nPackages:\n  - A\n  - B\n", "file name");
        Assert.Equal(("Lab", true), (g.Name, g.ContinueAfterFailure)); // carrying on is the default
        Assert.Equal(new[] { "A", "B" }, g.Packages);
        Assert.Equal("file name", GroupRepository.Parse("Packages: [A]", "file name").Name);
        var back = GroupRepository.Parse(GroupRepository.Serialize(new PackageGroup { Name = "X", Description = "d", Packages = ["A"], ContinueAfterFailure = true }), "f");
        Assert.Equal(("X", "d", true), (back.Name, back.Description, back.ContinueAfterFailure));
    }

    /// <summary>Which steps (by number) ran a process on the computer.</summary>
    private int[] Ran(string computer) =>
        [.. Host(computer).Processes.Calls.Select(c => int.Parse(System.Text.RegularExpressions.Regex.Match(c, @"step(\d+)\.cmd").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))];
}
