using Microsoft.AspNetCore.Builder;
using OpenDeploy.Client;
using OpenDeploy.Core.Common;
using OpenDeploy.Core.Packages;
using OpenDeploy.Engine;
using OpenDeploy.Engine.Tests;
using OpenDeploy.Protocol;

namespace OpenDeploy.Server.Tests;

/// <summary>
/// Runs the real server on a local socket and talks to it with the real client,
/// deploying to simulated computers.
/// </summary>
public sealed class ServerTests : IAsyncLifetime, IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Dictionary<string, FakeRemoteHost> _hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly FakeDirectory _directory = new();
    private WebApplication? _app;
    private ServerClient? _client;

    private ServerClient Client => _client!;
    private PackageRepository Repo => new(_dir.Combine("data", "Packages"));

    private FakeRemoteHost Host(string name)
    {
        lock (_hosts)
        {
            if (!_hosts.TryGetValue(name, out var h))
            {
                h = new FakeRemoteHost(name, _dir.Combine("targets"));
                _hosts[name] = h;
            }
            return h;
        }
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir.Combine("runners"));
        File.WriteAllText(_dir.Combine("runners", "r.exe"), "runner");
        // Windows: a uniquely named pipe, so the tests cover the real pipe and its security.
        var socket = OperatingSystem.IsWindows() ? $"OpenDeployTest-{Guid.NewGuid():N}" : _dir.Combine("od.sock");
        var settings = new ServerSettings { Paths = new OpenDeployPaths(_dir.Combine("data")), Endpoint = socket };
        _app = ServerApp.Build(settings, new ServerServices
        {
            HostFactory = Host,
            Runners = new RunnerFiles(_dir.Combine("runners", "r.exe"), _dir.Combine("runners", "r.exe")),
            Directory = _directory,
            Timings = new EngineTimings
            {
                PollInterval = TimeSpan.FromMilliseconds(10),
                OfflinePollInterval = TimeSpan.FromMilliseconds(10),
                SettleDelay = TimeSpan.Zero,
                StoppedGrace = TimeSpan.FromSeconds(2),
            },
        });
        await _app.StartAsync();
        _client = new ServerClient(socket, TimeSpan.FromSeconds(30));

        var p = Repo.Create("Hello");
        p.Definition.Steps.Add(new PackageStep { Name = "Say hello", Type = StepTypes.Command, Command = "echo hello" });
        PackageRepository.Save(p.Directory, p.Definition);
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    public void Dispose() => _dir.Dispose();

    private async Task<DeploymentView> WaitForCompletion(string id)
    {
        for (var i = 0; i < 500; i++)
        {
            var view = await Client.GetDeploymentAsync(id);
            if (view.Summary.State == DeploymentStates.Completed)
            {
                return view;
            }
            await Task.Delay(20);
        }
        throw new TimeoutException("The deployment didn't finish.");
    }

    [Fact]
    public async Task Reports_its_status()
    {
        var status = await Client.GetStatusAsync();
        Assert.Equal(_dir.Combine("data"), status.DataRoot);
        Assert.Equal(0, status.RunningDeployments);
    }

    [Fact]
    public async Task Lists_and_checks_packages()
    {
        var p = Assert.Single(await Client.GetPackagesAsync());
        Assert.Equal("Hello", p.Name);
        Assert.Empty(await Client.ValidatePackageAsync("Hello"));
        var ex = await Assert.ThrowsAsync<ServerException>(() => Client.ValidatePackageAsync("Nope"));
        Assert.Equal(404, ex.StatusCode);
    }

    [Fact]
    public async Task Describes_a_package()
    {
        var p = Repo.Get("Hello");
        p.Definition.Conditions.Add(new Condition { Type = ConditionTypes.Architecture, Value = ["x64"] });
        p.Definition.Steps[0].Conditions.Add(new Condition { Type = ConditionTypes.LoggedOnUser, State = "NotLoggedOn" });
        PackageRepository.Save(p.Directory, p.Definition);
        Directory.CreateDirectory(Path.Combine(p.FilesPath, "sub"));
        File.WriteAllText(Path.Combine(p.FilesPath, "sub", "setup.msi"), "x");

        var d = await Client.GetPackageAsync("hello");
        Assert.Equal("Hello", d.Name);
        Assert.Equal("Architecture is x64", Assert.Single(d.Conditions));
        var step = Assert.Single(d.Steps);
        Assert.Equal((1, "Say hello", "Command", "echo hello"), (step.Number, step.Name, step.Type, step.Summary));
        Assert.Equal("Nobody is logged on", Assert.Single(step.Conditions));
        Assert.Equal(Path.Combine("sub", "setup.msi"), Assert.Single(d.Files));
        Assert.Empty(d.Problems);
        Assert.Equal(404, (await Assert.ThrowsAsync<ServerException>(() => Client.GetPackageAsync("Nope"))).StatusCode);
    }

    [Fact]
    public async Task Deploys_and_keeps_history()
    {
        Host("PC2").Processes.ExitCodes["hello"] = 1603;
        var started = await Client.StartDeploymentAsync(new DeploymentRequest("Hello", new TargetQuery(["PC1", "pc2", "PC1"])));
        Assert.Equal(2, started.Targets);

        var view = await WaitForCompletion(started.Id);
        Assert.Equal((1, 1), (view.Summary.Success, view.Summary.Failed));
        var pc1 = view.Targets.Single(t => t.Computer == "PC1");
        Assert.Equal(RunStatus.Success, pc1.State);
        Assert.Equal("Say hello", Assert.Single(pc1.Steps).Name);
        Assert.Equal(1603, view.Targets.Single(t => t.Computer.Equals("PC2", StringComparison.OrdinalIgnoreCase)).Steps[0].ExitCode);

        var list = await Client.GetDeploymentsAsync();
        Assert.Equal(started.Id, Assert.Single(list).Id);
        Assert.Single(Directory.GetFiles(_dir.Combine("data", "History")));
        Assert.Equal(started.Id, (await Client.GetDeploymentAsync(started.Id[..8])).Summary.Id);
    }

    [Fact]
    public async Task Exports_and_imports_packages()
    {
        await Client.UploadPackageFileAsync("Hello", "readme.txt", new MemoryStream([1, 2, 3]));
        await Client.SaveGroupAsync(new GroupSave("Lab", null, ["Hello"], true, null));

        using var export = new MemoryStream();
        var notes = await Client.ExportAsync(new ExportRequest([], ["Lab"]), export);
        Assert.Empty(notes);
        Assert.True(export.Length > 0);

        // Import it back: the names are taken, so keep both.
        export.Position = 0;
        var uploaded = await Client.UploadImportAsync(export);
        Assert.True(uploaded.IncludesFiles);
        var p = Assert.Single(uploaded.Preview.Packages);
        Assert.True(p.Exists);
        Assert.True(Assert.Single(uploaded.Preview.Groups).Exists);

        var summary = await Client.ImportArchiveAsync(new ArchiveImportRequest(uploaded.Id, IfExists: "KeepBoth"));
        Assert.Equal(new[] { "Hello (2)" }, summary.Imported);
        Assert.Equal(new[] { "Lab (2)" }, summary.Groups);
        Assert.Contains((await Client.GetPackageSourceAsync("Hello (2)")).Files, f => f.Path == "readme.txt");

        // An upload is used once.
        var again = await Assert.ThrowsAsync<ServerException>(() => Client.ImportArchiveAsync(new ArchiveImportRequest(uploaded.Id)));
        Assert.Contains("gone", again.Message, StringComparison.Ordinal);
        var bad = await Assert.ThrowsAsync<ServerException>(() => Client.UploadImportAsync(new MemoryStream("nope"u8.ToArray())));
        Assert.Contains("isn't an OpenDeploy export", bad.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Imports_from_PDQ_Deploy()
    {
        Directory.CreateDirectory(_dir.Combine("repo", "7zip"));
        File.WriteAllText(_dir.Combine("repo", "7zip", "7z.msi"), "msi");
        var sep = Path.DirectorySeparatorChar;   // a backslash on Windows, where PDQ runs
        var xml = $$"""
            <?xml version="1.0" encoding="utf-8"?>
            <AdminArsenal.Export Code="PDQDeploy" Name="PDQ Deploy" Version="19.6.29.0" MinimumVersion="15.0">
              <Folder>
                <Children type="list">
                  <Package>
                    <PackageDefinition name="Definition">
                      <Steps type="list">
                        <InstallStep><FileName>$(Repository){{sep}}7zip{{sep}}7z.msi</FileName><Parameters>/qn</Parameters><TypeName>Install</TypeName></InstallStep>
                      </Steps>
                    </PackageDefinition>
                    <Name>7Zip</Name>
                  </Package>
                  <Package>
                    <PackageDefinition name="Definition">
                      <Steps type="list">
                        <InstallStep><FileName>{{_dir.Combine("repo", "nope.exe")}}</FileName><TypeName>Install</TypeName></InstallStep>
                      </Steps>
                    </PackageDefinition>
                    <Name>Hello</Name>
                  </Package>
                </Children>
                <Name>Lab</Name>
                <Path>Lab</Path>
              </Folder>
            </AdminArsenal.Export>
            """;
        var request = new PdqImportRequest([xml], _dir.Combine("repo"));

        var preview = await Client.PreviewPdqImportAsync(request);
        Assert.Equal(new[] { "7Zip", "Hello" }, preview.Packages.Select(p => p.Name));
        Assert.False(preview.Packages[0].Exists);
        Assert.Empty(preview.Packages[0].MissingFiles);
        Assert.Contains("removed /qn", preview.Packages[0].Adjusted[0], StringComparison.Ordinal);
        Assert.True(preview.Packages[1].Exists);                      // the test package is called Hello
        Assert.Single(preview.Packages[1].MissingFiles);
        Assert.Equal("Lab", Assert.Single(preview.Groups).Name);

        var summary = await Client.ImportPdqAsync(request with { CopyFiles = true, IfExists = "KeepBoth" });
        Assert.Equal(new[] { "7Zip", "Hello (2)" }, summary.Imported);
        Assert.Equal(new[] { "Lab" }, summary.Groups);
        Assert.Single(summary.Problems);                              // nope.exe couldn't be copied in
        var source = await Client.GetPackageSourceAsync("7Zip");
        Assert.Equal("7z.msi", Assert.Single(source.Files).Path);
        Assert.Empty(source.Problems);
        Assert.Equal(new[] { "7Zip", "Hello (2)" }, (await Client.GetGroupsAsync()).Single(g => g.Name == "Lab").Packages);

        var bad = await Assert.ThrowsAsync<ServerException>(() => Client.PreviewPdqImportAsync(new PdqImportRequest(["<x/>"], null)));
        Assert.Contains("isn't a PDQ Deploy export", bad.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Edits_copies_and_deletes_packages_and_their_files()
    {
        // A new package, from the editor's YAML.
        var yaml = "Name: Acme Tool\nVersion: '2.0'\nSteps:\n  - Name: Install\n    Type: Install\n    File: setup.msi\n";
        var saved = await Client.SavePackageAsync(new PackageSaveRequest(yaml, null));
        Assert.Equal("Acme Tool", saved.Name);
        Assert.Contains(saved.Problems, p => p.Contains("setup.msi", StringComparison.Ordinal)); // saved, but not deployable yet

        // A large installer streams in (over the 30 MB default request limit).
        var big = new byte[31 * 1024 * 1024];
        big[^1] = 7;
        var file = await Client.UploadPackageFileAsync("acme tool", "setup.msi", new MemoryStream(big));
        Assert.Equal(("setup.msi", (long)big.Length), (file.Path, file.Size));
        await Client.UploadPackageFileAsync("Acme Tool", "extras/readme.txt", new MemoryStream([1, 2, 3]));

        var source = await Client.GetPackageSourceAsync("Acme Tool");
        Assert.Empty(source.Problems);
        Assert.Contains("Acme Tool", source.Yaml, StringComparison.Ordinal);
        Assert.Equal(new[] { Path.Combine("extras", "readme.txt"), "setup.msi" }, source.Files.Select(f => f.Path));

        // Rename it; the files go too.
        saved = await Client.SavePackageAsync(new PackageSaveRequest(yaml.Replace("Name: Acme Tool", "Name: Acme Tool 2", StringComparison.Ordinal), "Acme Tool"));
        Assert.Equal("Acme Tool 2", saved.Name);
        Assert.Equal(2, (await Client.GetPackageSourceAsync("Acme Tool 2")).Files.Count);
        Assert.Equal(404, (await Assert.ThrowsAsync<ServerException>(() => Client.GetPackageSourceAsync("Acme Tool"))).StatusCode);

        // Bad input is refused with a reason.
        Assert.Equal(400, (await Assert.ThrowsAsync<ServerException>(() => Client.SavePackageAsync(new PackageSaveRequest(yaml.Replace("Acme Tool", "Hello", StringComparison.Ordinal), null)))).StatusCode);
        Assert.Equal(400, (await Assert.ThrowsAsync<ServerException>(() => Client.UploadPackageFileAsync("Acme Tool 2", "../../evil.exe", new MemoryStream([1])))).StatusCode);
        Assert.Equal(404, (await Assert.ThrowsAsync<ServerException>(() => Client.DeletePackageFileAsync("Acme Tool 2", "nope.txt"))).StatusCode);

        await Client.DeletePackageFileAsync("Acme Tool 2", "extras/readme.txt");
        var copy = await Client.CopyPackageAsync("Acme Tool 2", "Acme Tool (test)");
        Assert.Empty(copy.Problems);
        Assert.Equal(new[] { "setup.msi" }, (await Client.GetPackageSourceAsync("Acme Tool (test)")).Files.Select(f => f.Path));

        await Client.DeletePackageAsync("Acme Tool 2");
        var names = (await Client.GetPackagesAsync()).Select(p => p.Name).ToList();
        Assert.DoesNotContain("Acme Tool 2", names);
        Assert.Contains("Acme Tool (test)", names);
    }

    [Fact]
    public async Task Saves_and_deploys_package_groups()
    {
        var bye = Repo.Create("Bye");
        bye.Definition.Steps.Add(new PackageStep { Name = "Say bye", Type = StepTypes.Command, Command = "echo bye" });
        PackageRepository.Save(bye.Directory, bye.Definition);

        Assert.Empty(await Client.GetGroupsAsync());
        var saved = await Client.SaveGroupAsync(new GroupSave("Starter", "New PCs", ["hello", "BYE"], true));
        Assert.Equal(new[] { "Hello", "Bye" }, saved.Packages); // exact names
        Assert.Empty(saved.Problems);
        Assert.Equal(400, (await Assert.ThrowsAsync<ServerException>(() => Client.SaveGroupAsync(new GroupSave("starter", null, ["Hello"], false)))).StatusCode);
        Assert.Equal(404, (await Assert.ThrowsAsync<ServerException>(() => Client.SaveGroupAsync(new GroupSave("X", null, ["Nope"], false)))).StatusCode);

        // Deploy the group: both packages run, in order; the record names the group.
        var started = await Client.StartDeploymentAsync(new DeploymentRequest(null, new TargetQuery(["PC1"]), Group: "starter"));
        var view = await WaitForCompletion(started.Id);
        Assert.Equal("Starter", view.Summary.Package);
        Assert.Equal(new[] { "Hello", "Bye" }, view.Summary.Packages);
        Assert.Equal(new[] { "Hello", "Bye" }, view.Targets[0].Steps.Select(st => st.Package));

        // A one-off set of packages.
        started = await Client.StartDeploymentAsync(new DeploymentRequest(null, new TargetQuery(["PC1"]), Packages: ["Bye", "Hello"]));
        view = await WaitForCompletion(started.Id);
        Assert.Equal("Bye + Hello", view.Summary.Package);

        saved = await Client.SaveGroupAsync(new GroupSave("Leavers", null, ["Bye"], false, OldName: "Starter"));
        Assert.Equal("Leavers", Assert.Single(await Client.GetGroupsAsync()).Name);
        await Client.DeleteGroupAsync("leavers");
        Assert.Empty(await Client.GetGroupsAsync());
        Assert.Equal(404, (await Assert.ThrowsAsync<ServerException>(() => Client.DeleteGroupAsync("leavers"))).StatusCode);
    }

    [Fact]
    public async Task Folders_hold_each_package_once_and_deploy_the_folders_inside_them()
    {
        var bye = Repo.Create("Bye");
        bye.Definition.Steps.Add(new PackageStep { Name = "Say bye", Type = StepTypes.Command, Command = "echo bye" });
        PackageRepository.Save(bye.Directory, bye.Definition);

        await Client.SaveGroupAsync(new GroupSave("Staff", null, ["Hello"], true));
        await Client.SaveGroupAsync(new GroupSave("Leavers", null, ["Bye"], true, Parent: "Staff"));
        var folders = await Client.GetGroupsAsync();
        Assert.Equal("Staff", folders.Single(f => f.Name == "Leavers").Parent);

        // Moving takes a package out of the folder it was in.
        await Client.MoveToFolderAsync(new FolderMove(["hello"], [], "Leavers", Before: "Bye"));
        folders = await Client.GetGroupsAsync();
        Assert.Empty(folders.Single(f => f.Name == "Staff").Packages);
        Assert.Equal(new[] { "Hello", "Bye" }, folders.Single(f => f.Name == "Leavers").Packages);
        Assert.Equal(400, (await Assert.ThrowsAsync<ServerException>(() => Client.MoveToFolderAsync(new FolderMove([], ["Staff"], "Leavers")))).StatusCode);

        // Deploying a folder deploys the folders inside it.
        var started = await Client.StartDeploymentAsync(new DeploymentRequest(null, new TargetQuery(["PC1"]), Group: "staff"));
        var view = await WaitForCompletion(started.Id);
        Assert.Equal(new[] { "Hello", "Bye" }, view.Summary.Packages);

        // Deleting a package takes it out of its folder; deleting a folder moves what's in it up.
        await Client.DeletePackageAsync("Bye");
        await Client.DeleteGroupAsync("Leavers");
        Assert.Equal(new[] { "Hello" }, Assert.Single(await Client.GetGroupsAsync()).Packages);
        Assert.Empty(await Client.GetFolderNotesAsync());
    }

    [Fact]
    public async Task Shows_live_progress_and_can_cancel()
    {
        Host("SLOW").Processes.Delay = TimeSpan.FromSeconds(20);
        var started = await Client.StartDeploymentAsync(new DeploymentRequest("Hello", new TargetQuery(["SLOW"])));

        DeploymentView? running = null;
        for (var i = 0; i < 200 && running?.Targets[0].State != "Running"; i++)
        {
            running = await Client.GetDeploymentAsync(started.Id);
            await Task.Delay(20);
        }
        Assert.Equal(DeploymentStates.Running, running!.Summary.State);
        Assert.Equal(1, (await Client.GetStatusAsync()).RunningDeployments);
        Assert.Equal(DeploymentStates.Running, Assert.Single(await Client.GetDeploymentsAsync()).State);

        await Client.CancelDeploymentAsync(started.Id);
        var done = await WaitForCompletion(started.Id);
        Assert.Equal(RunStatus.Cancelled, Assert.Single(done.Targets).State);
    }

    [Fact]
    public async Task Resolves_targets_from_names_and_Active_Directory()
    {
        _directory.Computers.AddRange(["pc10.contoso.com", "pc11.contoso.com"]);
        var names = await Client.ResolveTargetsAsync(new TargetQuery(["PC1"], new DirectoryQueryDto(Group: "Finance PCs")));
        Assert.Equal(new[] { "PC1", "pc10.contoso.com", "pc11.contoso.com" }, names);
        Assert.Equal("Finance PCs", _directory.LastQuery!.Group);
    }

    [Fact]
    public async Task Browses_searches_and_expands_Active_Directory()
    {
        var top = Assert.Single(await Client.GetDirectoryChildrenAsync(null));
        Assert.Equal(("contoso.com", "Domain", true), (top.Name, top.Kind, top.HasChildren));
        var inside = await Client.GetDirectoryChildrenAsync(top.DistinguishedName);
        Assert.Equal(new[] { "Workstations", "Lab PCs" }, inside.Select(i => i.Name));
        Assert.False(inside[1].HasChildren); // groups are added, not opened
        var pcs = await Client.GetDirectoryChildrenAsync(inside[0].DistinguishedName);
        Assert.True(pcs.Single(p => p.Name == "PC-OLD").Disabled);

        Assert.Equal("PC-001", Assert.Single(await Client.SearchDirectoryAsync("001")).Name);

        var names = await Client.GetDirectoryComputersAsync(new DirectoryComputersRequest(
            [new DirectoryRef(inside[0].DistinguishedName, "OU"), new DirectoryRef(inside[1].DistinguishedName, "Group"), new DirectoryRef(pcs[0].DistinguishedName, "Computer")]));
        Assert.Equal(new[] { "lab-01.contoso.com", "lab-02.contoso.com", "pc-001.contoso.com" }, names);
        names = await Client.GetDirectoryComputersAsync(new DirectoryComputersRequest([new DirectoryRef(inside[0].DistinguishedName, "OU")], IncludeDisabled: true));
        Assert.Equal(new[] { "pc-001.contoso.com", "pc-old.contoso.com" }, names);
    }

    [Fact]
    public async Task Refuses_bad_requests_with_a_reason()
    {
        var unknown = await Assert.ThrowsAsync<ServerException>(() => Client.StartDeploymentAsync(new DeploymentRequest("Nope", new TargetQuery(["PC1"]))));
        Assert.Equal(404, unknown.StatusCode);
        Assert.Contains("Nope", unknown.Message, StringComparison.Ordinal);

        var none = await Assert.ThrowsAsync<ServerException>(() => Client.StartDeploymentAsync(new DeploymentRequest("Hello", new TargetQuery([]))));
        Assert.Equal(400, none.StatusCode);

        var broken = Repo.Create("Broken");
        broken.Definition.Steps.Add(new PackageStep { Name = "Install", Type = StepTypes.Install, File = "missing.msi" });
        PackageRepository.Save(broken.Directory, broken.Definition);
        var invalid = await Assert.ThrowsAsync<ServerException>(() => Client.StartDeploymentAsync(new DeploymentRequest("Broken", new TargetQuery(["PC1"]))));
        Assert.Contains("missing.msi", invalid.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Serves_the_popular_list()
    {
        Assert.Contains(await Client.GetPopularAsync(), p => p.Id == "7zip.7zip");
    }

    [Fact]
    public async Task Says_clearly_when_the_server_is_not_running()
    {
        using var client = new ServerClient(OperatingSystem.IsWindows() ? $"OpenDeployTest-{Guid.NewGuid():N}" : _dir.Combine("nothing-here.sock"));
        var ex = await Assert.ThrowsAsync<ServerUnavailableException>(() => client.GetStatusAsync());
        Assert.Contains("isn't running", ex.Message, StringComparison.Ordinal);
    }

    private sealed class FakeDirectory : IDirectoryLookup
    {
        public List<string> Computers { get; } = [];
        public DirectoryQuery? LastQuery { get; private set; }

        public IReadOnlyList<string> FindComputers(DirectoryQuery query)
        {
            LastQuery = query;
            return Computers;
        }

        // A small domain: an OU with two computers (one disabled) and a group of lab PCs.
        private const string Domain = "DC=contoso,DC=com";
        private const string Ou = "OU=Workstations," + Domain;
        private const string Lab = "CN=Lab PCs,OU=Groups," + Domain;
        private static readonly DirectoryItem[] Items =
        [
            new("contoso.com", Domain, DirectoryKinds.Domain),
            new("Workstations", Ou, DirectoryKinds.OrganizationalUnit),
            new("Lab PCs", Lab, DirectoryKinds.Group),
            new("PC-001", "CN=PC-001," + Ou, DirectoryKinds.Computer, "pc-001.contoso.com"),
            new("PC-OLD", "CN=PC-OLD," + Ou, DirectoryKinds.Computer, "pc-old.contoso.com", Disabled: true),
        ];

        public IReadOnlyList<DirectoryItem> Children(string? parentDistinguishedName) => parentDistinguishedName switch
        {
            null => [Items[0]],
            Domain => [Items[1], Items[2]],
            Ou => [Items[3], Items[4]],
            _ => [],
        };

        public IReadOnlyList<DirectoryItem> Search(string text) =>
            [.. Items.Skip(1).Where(i => i.Name.Contains(text, StringComparison.OrdinalIgnoreCase))];

        public IReadOnlyList<string> ComputersIn(string distinguishedName, string kind, bool includeDisabled) => kind switch
        {
            DirectoryKinds.Computer => [Items.Single(i => i.DistinguishedName == distinguishedName).DnsName!],
            DirectoryKinds.Group => ["lab-01.contoso.com", "lab-02.contoso.com"],
            _ => [.. Items.Where(i => i.Kind == DirectoryKinds.Computer && (includeDisabled || !i.Disabled)).Select(i => i.DnsName!)],
        };
    }
}
