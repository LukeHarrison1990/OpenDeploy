using OpenDeploy.Core.Packages;
using OpenDeploy.Protocol;

namespace OpenDeploy.Engine.Tests;

public sealed class EngineTests : IDisposable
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

    public EngineTests()
    {
        _repo = new PackageRepository(_dir.Combine("Packages"));
        Directory.CreateDirectory(_dir.Combine("runners"));
        File.WriteAllText(_dir.Combine("runners", "x64.exe"), "x64 runner");
        File.WriteAllText(_dir.Combine("runners", "x86.exe"), "x86 runner");
        _runners = new RunnerFiles(_dir.Combine("runners", "x64.exe"), _dir.Combine("runners", "x86.exe"));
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

    private ExpandedPackage Package(params PackageStep[] steps)
    {
        var p = _repo.Create("Test package");
        p.Definition.Steps.AddRange(steps);
        File.WriteAllText(Path.Combine(p.FilesPath, "readme.txt"), "package file");
        PackageRepository.Save(p.Directory, p.Definition);
        return new PackageExpander(_repo).Expand(_repo.Get("Test package"));
    }

    private static PackageStep Cmd(string name, string command) => new() { Name = name, Type = StepTypes.Command, Command = command };

    private Task<DeploymentRecord> Deploy(ExpandedPackage package, params string[] targets) =>
        Deploy(package, new DeploymentOptions(), null, targets);

    private Task<DeploymentRecord> Deploy(ExpandedPackage package, DeploymentOptions options, IProgress<TargetUpdate>? progress, params string[] targets) =>
        new DeploymentEngine(Host, _runners, Fast).DeployAsync(package, targets, options, progress);

    [Fact]
    public async Task Deploys_to_several_computers_and_reports_each()
    {
        var package = Package(Cmd("Say hello", "echo hello"), Cmd("Maybe fail", "risky"));
        Host("PC-OFF").Reachable = false;
        Host("PC-BAD").Processes.ExitCodes["risky"] = 1603;
        Host("PC-OK").Processes.Delay = TimeSpan.FromMilliseconds(100);

        var updates = new List<TargetUpdate>();
        var record = await Deploy(package, new DeploymentOptions { ThrottleLimit = 2 }, new SyncProgress<TargetUpdate>(updates.Add), "PC-OK", "PC-OFF", "PC-BAD");

        Assert.Equal(3, record.Targets);
        Assert.Equal((1, 1, 1), (record.Success, record.Failed, record.Offline));
        var ok = record.Results.Single(r => r.Computer == "PC-OK");
        Assert.Equal(new[] { "Say hello", "Maybe fail" }, ok.Steps.Select(s => s.Name));
        var bad = record.Results.Single(r => r.Computer == "PC-BAD");
        Assert.Equal(1603, bad.Steps[1].ExitCode);
        Assert.Contains("Maybe fail", bad.Message, StringComparison.Ordinal);

        // Cleaned up: no job folder and no service left behind.
        Assert.Empty(Directory.GetDirectories(Path.Combine(Host("PC-OK").AdminShare, "OpenDeploy")));
        Assert.Equal(0, Host("PC-OK").ServiceCount);
        Assert.StartsWith("\"%SystemRoot%\\OpenDeploy\\", Host("PC-OK").ServicesCreated[0], StringComparison.Ordinal);

        Assert.Contains(updates, u => u.Computer == "PC-OK" && u.State == "Running" && u.Detail is not null && u.Detail.StartsWith("Step ", StringComparison.Ordinal));
        Assert.Contains(updates, u => u.Computer == "PC-OFF" && u.State == RunStatus.Offline);
    }

    [Fact]
    public async Task Resumes_after_a_restart()
    {
        var package = Package(Cmd("Before", "echo before"), new PackageStep { Name = "Restart", Type = StepTypes.Reboot }, Cmd("After", "echo after"));
        var record = await Deploy(package, "PC1");

        var result = Assert.Single(record.Results);
        Assert.Equal(RunStatus.Success, result.Status);
        Assert.Equal(new[] { "Before", "Restart", "After" }, result.Steps.Select(s => s.Name));
        Assert.Equal(2, Host("PC1").RunnerStarts);
        Assert.Single(Host("PC1").System.Restarts);
    }

    [Fact]
    public async Task Gives_up_after_too_many_restarts()
    {
        var package = Package(new PackageStep { Name = "R1", Type = StepTypes.Reboot }, new PackageStep { Name = "R2", Type = StepTypes.Reboot }, Cmd("End", "echo"));
        var record = await Deploy(package, new DeploymentOptions { MaxReboots = 1 }, null, "PC1");
        Assert.Equal(RunStatus.Failed, record.Results[0].Status);
        Assert.Contains("more than 1", record.Results[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Copies_the_right_runner_and_the_package_files()
    {
        var package = Package(Cmd("Step", "echo"));
        Host("OLD32").Is64Bit = false;
        await Deploy(package, new DeploymentOptions { KeepRemoteFiles = true }, null, "OLD32", "NEW64");

        Assert.Equal("x86 runner", Host("OLD32").CopiedRunner);
        Assert.Equal("x64 runner", Host("NEW64").CopiedRunner);
        var jobDir = Directory.GetDirectories(Path.Combine(Host("NEW64").AdminShare, "OpenDeploy")).Single();
        Assert.Equal("package file", File.ReadAllText(Path.Combine(jobDir, "files", "0", "readme.txt")));
        Assert.True(File.Exists(Path.Combine(jobDir, JobFiles.Log)));
    }

    [Fact]
    public async Task Copies_an_installer_from_where_it_is()
    {
        // Like \\dc1\netlogon\app\setup.msi: not in the package, read by the server when it deploys.
        Directory.CreateDirectory(_dir.Combine("share", "app"));
        var msi = _dir.Combine("share", "app", "setup.msi");
        File.WriteAllText(msi, "installer");
        var package = Package(new PackageStep { Name = "Install", Type = StepTypes.Install, File = msi });

        var record = await Deploy(package, new DeploymentOptions { KeepRemoteFiles = true }, null, "PC1");

        Assert.Equal(RunStatus.Success, record.Results[0].Status);
        var jobDir = Directory.GetDirectories(Path.Combine(Host("PC1").AdminShare, "OpenDeploy")).Single();
        Assert.Equal("installer", File.ReadAllText(Path.Combine(jobDir, "files", "1", "setup.msi")));
        Assert.False(File.Exists(Path.Combine(jobDir, "files", "1", "readme.txt")));
        Assert.Contains(Host("PC1").Processes.Calls, c => c.Contains(Path.Combine("files", "1", "setup.msi"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Says_when_an_outside_installer_cant_be_read()
    {
        var msi = _dir.Combine("share", "gone", "setup.msi");
        var package = Package(new PackageStep { Name = "Install", Type = StepTypes.Install, File = msi });

        var record = await Deploy(package, "PC1");

        Assert.Equal(RunStatus.Failed, record.Results[0].Status);
        Assert.Contains(msi, record.Results[0].Message, StringComparison.Ordinal);
        Assert.Contains("account", record.Results[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Skipped_when_package_conditions_are_not_met()
    {
        var p = _repo.Create("Servers only");
        p.Definition.Steps.Add(Cmd("Step", "echo"));
        p.Definition.Conditions.Add(new Condition { Type = ConditionTypes.OS, ProductType = ["Server"] });
        PackageRepository.Save(p.Directory, p.Definition);
        var record = await Deploy(new PackageExpander(_repo).Expand(_repo.Get("Servers only")), "PC1");
        Assert.Equal(1, record.Skipped);
        Assert.Empty(Host("PC1").Processes.Calls);
    }

    [Fact]
    public async Task History_round_trips_and_finds_by_short_id()
    {
        var record = await Deploy(Package(Cmd("Step", "echo")), "PC1", "PC2");
        var history = new HistoryStore(_dir.Combine("History"));
        history.Save(record);

        var listed = Assert.Single(history.List());
        Assert.Equal(record.Id, listed.Id);
        Assert.Equal(2, listed.Results.Count);
        Assert.Equal(record.Id, history.Find(record.Id[..8])!.Id);
        Assert.Null(history.Find("zzzzzzzz"));
    }

    [Fact]
    public void Reads_history_written_by_the_PowerShell_prototype()
    {
        // As written by Start-ODDeployment in prototype/powershell (ConvertTo-Json, Windows PowerShell 5.1).
        const string json = """
            {
                "Id":  "3f2a9c1b7d6e4f00a1b2c3d4e5f60718",
                "Package":  "7-Zip",
                "PackageVersion":  "26.06",
                "Started":  "2026-12-04T16:05:11.1234567+00:00",
                "Finished":  "2026-12-04T16:07:40.7654321+00:00",
                "RunBy":  "CONTOSO\\harrisonl",
                "Console":  "ADMIN01",
                "Targets":  1,
                "Success":  1,
                "Warning":  0,
                "Skipped":  0,
                "Failed":  0,
                "Offline":  0,
                "Results":  [
                    {
                        "Computer":  "PC01",
                        "Status":  "Success",
                        "Message":  null,
                        "RebootRequired":  false,
                        "StartTime":  "2026-12-04T16:05:11.5000000+00:00",
                        "EndTime":  "2026-12-04T16:07:40.0000000+00:00",
                        "DurationSeconds":  149,
                        "Steps":  [
                            {
                                "Index":  0,
                                "Name":  "Install 7-Zip 26.06",
                                "Type":  "Install",
                                "Status":  "Success",
                                "ExitCode":  0,
                                "Message":  null,
                                "Output":  "",
                                "StartTime":  "2026-12-04T16:05:20.0000000+00:00",
                                "DurationSeconds":  12.4
                            }
                        ]
                    }
                ]
            }
            """;
        var dir = _dir.Combine("History");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "20261204-160511_3f2a9c1b.json"), json);

        var record = Assert.Single(new HistoryStore(dir).List());
        Assert.Equal("7-Zip", record.Package);
        Assert.Equal("CONTOSO\\harrisonl", record.RunBy);
        var step = Assert.Single(Assert.Single(record.Results).Steps);
        Assert.Equal(0, step.ExitCode);
        Assert.Equal(12.4, step.DurationSeconds);
        Assert.NotNull(new HistoryStore(dir).Find("3f2a9c1b"));
    }

    [Fact]
    public void Active_Directory_filters()
    {
        string Resolve(string g) => $"CN={g},OU=Groups,DC=contoso,DC=com";
        Assert.Equal("(&(objectCategory=computer)(!(userAccountControl:1.2.840.113556.1.4.803:=2)))",
            ActiveDirectoryLookup.BuildFilter(new DirectoryQuery(), Resolve));
        Assert.Equal("(&(objectCategory=computer)(memberOf:1.2.840.113556.1.4.1941:=CN=Finance \\28UK\\29,OU=Groups,DC=contoso,DC=com)(name=FIN-*))",
            ActiveDirectoryLookup.BuildFilter(new DirectoryQuery { Group = "Finance (UK)", Filter = "name=FIN-*", IncludeDisabled = true }, Resolve));
    }

    [Fact]
    public void Target_lists_merge_names_and_files()
    {
        var file = _dir.Combine("targets.txt");
        File.WriteAllLines(file, ["Name,Site", "# comment", "PC3,London", "pc1", "", "\"PC4\""]);
        Assert.Equal(new[] { "PC1", "PC2", "PC3", "PC4" }, TargetList.Build(["PC1, PC2"], file));
    }

    [Fact]
    public void Job_carries_nested_steps_with_their_files_and_conditions()
    {
        var child = _repo.Create("Child");
        child.Definition.Steps.Add(new PackageStep { Name = "Child install", Type = StepTypes.Install, File = "c.msi", SuccessCodes = [0, 1638] });
        child.Definition.Conditions.Add(new Condition { Type = ConditionTypes.Architecture, Value = ["x64"] });
        PackageRepository.Save(child.Directory, child.Definition);
        var parent = _repo.Create("Parent");
        parent.Definition.Steps.Add(Cmd("First", "echo"));
        parent.Definition.Steps.Add(new PackageStep { Name = "Run child", Type = StepTypes.Nested, Package = "Child" });
        PackageRepository.Save(parent.Directory, parent.Definition);

        var job = JobBuilder.Build(new PackageExpander(_repo).Expand(_repo.Get("Parent")), "abcdef0123456789");
        Assert.Equal(new[] { "First", "Child install" }, job.Steps.Select(s => s.Name));
        Assert.Equal("files\\1", job.Steps[1].FilesRoot);
        Assert.Equal(new long[] { 0, 1638 }, job.Steps[1].SuccessCodes);
        Assert.Equal("Architecture", Assert.Single(job.Steps[1].Conditions).Type);
        Assert.Equal(new long[] { 0, 3010, 1641 }, job.Steps[0].SuccessCodes);
    }
}

/// <summary>Progress that reports on the calling thread, so tests see every update.</summary>
internal sealed class SyncProgress<T>(Action<T> action) : IProgress<T>
{
    public void Report(T value) => action(value);
}
