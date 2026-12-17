using Microsoft.AspNetCore.Builder;
using OpenDeploy.Client;
using OpenDeploy.Core.Common;
using OpenDeploy.Core.Inventory;
using OpenDeploy.Core.Packages;
using OpenDeploy.Engine;
using OpenDeploy.Engine.Tests;
using OpenDeploy.Protocol;

namespace OpenDeploy.Server.Tests;

/// <summary>
/// The inventory end to end: the real server on a local socket, the real client, and simulated
/// computers whose runner really scans (a pretend Windows).
/// </summary>
public sealed class InventoryServerTests : IAsyncLifetime, IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Dictionary<string, FakeRemoteHost> _hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly FakeDirectory _directory = new();
    private readonly FakeWake _wake = new();
    private WebApplication? _app;
    private ServerClient? _client;

    private ServerClient Client => _client!;

    private FakeRemoteHost Host(string name)
    {
        lock (_hosts)
        {
            if (!_hosts.TryGetValue(name, out var h))
            {
                h = new FakeRemoteHost(name, _dir.Combine("targets"));
                h.Inventory.Software.Add(new SoftwareItem { Name = "Google Chrome", Version = "131.0.6778.86" });
                _hosts[name] = h;
            }
            return h;
        }
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir.Combine("runners"));
        File.WriteAllText(_dir.Combine("runners", "r.exe"), "runner");
        var socket = OperatingSystem.IsWindows() ? $"OpenDeployTest-{Guid.NewGuid():N}" : _dir.Combine("od.sock");
        _app = ServerApp.Build(new ServerSettings { Paths = new OpenDeployPaths(_dir.Combine("data")), Endpoint = socket }, new ServerServices
        {
            HostFactory = Host,
            Runners = new RunnerFiles(_dir.Combine("runners", "r.exe"), _dir.Combine("runners", "r.exe")),
            Directory = _directory,
            Wake = _wake,
            Timings = new EngineTimings { PollInterval = TimeSpan.FromMilliseconds(10), StoppedGrace = TimeSpan.FromSeconds(2), SettleDelay = TimeSpan.Zero },
            InventoryTimings = new InventoryTimings { Tick = TimeSpan.FromMilliseconds(50) },
        });
        await _app.StartAsync();
        _client = new ServerClient(socket, TimeSpan.FromSeconds(30));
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

    private InventoryService Inventory => (InventoryService)_app!.Services.GetService(typeof(InventoryService))!;

    private async Task<ComputerView> WaitForScan(string name)
    {
        for (var i = 0; i < 300; i++)
        {
            var c = (await Client.GetComputersAsync()).FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (c is { LastAttempt: not null, Activity: null })
            {
                return c;
            }
            await Task.Delay(20);
        }
        throw new TimeoutException($"{name} wasn't scanned.");
    }

    [Fact]
    public async Task Added_computers_are_scanned_and_their_details_kept()
    {
        Host("LAB-01").Inventory.System.Model = "OptiPlex 7010";

        var result = await Client.AddComputersAsync(new AddComputersRequest(["LAB-01", "lab-01", "LAB-02"]));
        Assert.Equal(["LAB-01", "LAB-02"], result.Added);

        var pc = await WaitForScan("LAB-01");
        await WaitForScan("LAB-02");
        Assert.Equal(ScanStatuses.Success, pc.ScanStatus);
        Assert.True(pc.Online);
        Assert.Equal("OptiPlex 7010", pc.Facts!.Model);
        Assert.Equal("Windows 11 Pro", pc.Facts.OsName);

        var detail = await Client.GetComputerAsync("lab-01");
        Assert.Equal("Google Chrome", detail.Report!.Software.Single().Name);
        Assert.Contains("Windows 11", detail.Collections);
        Assert.Contains(detail.Changes, c => c.Kind == ChangeKinds.Added);

        var chrome = Assert.Single(await Client.GetSoftwareAsync("chrome"));
        Assert.Equal(2, chrome.Computers);
        Assert.Equal(2, (await Client.GetSoftwareInstallsAsync("Google Chrome")).Count);

        var status = await Client.GetInventoryStatusAsync();
        Assert.Equal((2, 0, 0), (status.Computers, status.Queued, status.Scanning));
        Assert.True(status.CanScan);
    }

    [Fact]
    public async Task Rescans_record_what_changed()
    {
        await Client.AddComputersAsync(new AddComputersRequest(["PC1"]));
        await WaitForScan("PC1");

        Host("PC1").Inventory.Software[0].Version = "132.0.1";
        Host("PC1").Inventory.Software.Add(new SoftwareItem { Name = "VLC media player", Version = "3.0.21" });
        var queued = await Client.ScanAsync(["PC1", "NOT-HERE"]);
        Assert.Equal(1, queued.Queued);
        Assert.Equal(["NOT-HERE"], queued.Unknown);
        await Inventory.WaitForScansAsync(TimeSpan.FromSeconds(10));

        var changes = await Client.GetChangesAsync("PC1");
        Assert.Contains(changes, c => c is { Kind: ChangeKinds.Updated, Item: "Google Chrome", Detail: "131.0.6778.86 → 132.0.1" });
        Assert.Contains(changes, c => c is { Kind: ChangeKinds.Installed, Item: "VLC media player" });
        Assert.Equal(2, Host("PC1").Scans);
    }

    [Fact]
    public async Task Offline_computers_are_marked_and_kept()
    {
        Host("OFF1").Reachable = false;
        await Client.AddComputersAsync(new AddComputersRequest(["OFF1"]));

        var pc = await WaitForScan("OFF1");

        Assert.False(pc.Online);
        Assert.Equal(ScanStatuses.Offline, pc.ScanStatus);
        Assert.Null(pc.LastScan);
        Assert.Contains("OFF1", await Client.GetCollectionMembersAsync("Offline"));
        Assert.Contains("OFF1", await Client.GetCollectionMembersAsync("Never scanned"));
    }

    [Fact]
    public async Task Collections_can_be_made_previewed_and_deployed_to()
    {
        Host("LAPTOP1").Inventory.System.Chassis = "Laptop";
        Host("DESK1").Inventory.System.Chassis = "Desktop";
        await Client.AddComputersAsync(new AddComputersRequest(["LAPTOP1", "DESK1"]));
        await WaitForScan("LAPTOP1");
        await WaitForScan("DESK1");

        var rule = new CollectionRule { Field = "Chassis", Operator = Operators.Is, Value = "Desktop" };
        var preview = await Client.PreviewCollectionAsync(new CollectionDefinition { Name = "Desks", Rules = [rule] });
        Assert.Equal(["DESK1"], preview.Computers);
        var bad = await Client.PreviewCollectionAsync(new CollectionDefinition { Name = "Bad", Rules = [new CollectionRule { Field = "Memory", Operator = Operators.LessThan, Value = "x" }] });
        Assert.Equal(["Memory: 'x' isn't a number."], bad.Problems);

        var folder = await Client.SaveCollectionAsync(new CollectionDefinition { Name = "Rooms", Kind = CollectionKinds.Folder });
        var saved = await Client.SaveCollectionAsync(new CollectionDefinition { Name = "Desks", Parent = folder.Definition.Id, Rules = [rule] });
        Assert.Equal(1, saved.Count);
        Assert.False(string.IsNullOrEmpty(saved.Definition.Id));
        var dup = await Assert.ThrowsAsync<ServerException>(() => Client.SaveCollectionAsync(new CollectionDefinition { Name = "desks", Parent = folder.Definition.Id, Rules = [rule] }));
        Assert.Contains("already a collection called", dup.Message, StringComparison.Ordinal);

        var all = await Client.GetCollectionsAsync();
        Assert.Contains(all, c => c.Definition.Name == "Rooms" && c.Count == 1);
        Assert.Contains(all, c => c.Definition.Id == BuiltInCollections.AllComputers && c.Count == 2);
        Assert.Equal(["DESK1"], (await Client.GetComputersAsync("Desks")).Select(c => c.Name));

        var builtIn = await Assert.ThrowsAsync<ServerException>(() => Client.DeleteCollectionAsync(BuiltInCollections.AllComputers));
        Assert.Equal(400, builtIn.StatusCode);

        // Deploy to a collection: its computers right now.
        var p = Repo().Create("Hello");
        p.Definition.Steps.Add(new PackageStep { Name = "Hi", Type = StepTypes.Command, Command = "echo hi" });
        PackageRepository.Save(p.Directory, p.Definition);
        Assert.Equal(["DESK1"], await Client.ResolveTargetsAsync(new TargetQuery(Collections: ["Desks"])));
        var started = await Client.StartDeploymentAsync(new DeploymentRequest("Hello", new TargetQuery(["PC9"], Collections: [saved.Definition.Id])));
        Assert.Equal(2, started.Targets);

        await Client.DeleteCollectionAsync(saved.Definition.Id);
        Assert.DoesNotContain(await Client.GetCollectionsAsync(), c => c.Definition.Name == "Desks");
    }

    private PackageRepository Repo() => new(_dir.Combine("data", "Packages"));

    [Fact]
    public async Task Packages_that_check_versions_get_an_outdated_collection()
    {
        var p = Repo().Create("Chrome");
        p.Definition.Conditions.Add(new Condition { Type = ConditionTypes.Application, Name = ["Google Chrome"], State = "NotInstalledOrOlder", Version = "132.0" });
        p.Definition.Steps.Add(new PackageStep { Name = "Install", Type = StepTypes.Command, Command = "echo" });
        PackageRepository.Save(p.Directory, p.Definition);
        Host("NEWER").Inventory.Software[0].Version = "133.0";
        await Client.AddComputersAsync(new AddComputersRequest(["OLDER", "NEWER"]));
        await WaitForScan("OLDER");
        await WaitForScan("NEWER");

        var outdated = Assert.Single(await Client.GetCollectionsAsync(), c => c.Definition.Package == "Chrome");
        Assert.Equal(1, outdated.Count);
        Assert.Equal(BuiltInCollections.OutdatedFolder, outdated.Definition.Parent);
        Assert.Equal(["OLDER"], await Client.GetCollectionMembersAsync(outdated.Definition.Id));
    }

    [Fact]
    public async Task Out_of_date_software_is_found_and_rescanned_after_updating()
    {
        var p = Repo().Create("Chrome");
        p.Definition.Conditions.Add(new Condition { Type = ConditionTypes.Application, Name = ["Google Chrome*"], State = "NotInstalledOrOlder", Version = "132.0" });
        p.Definition.Steps.Add(new PackageStep { Name = "Install", Type = StepTypes.Command, Command = "echo" });
        PackageRepository.Save(p.Directory, p.Definition);
        Host("NEWER").Inventory.Software[0].Version = "133.0";
        Host("OLDER").Inventory.Software.Add(new SoftwareItem { Name = "Google Chrome", Version = "120.0", User = @"SCHOOL\jsmith" });
        await Client.AddComputersAsync(new AddComputersRequest(["OLDER", "NEWER"]));
        await WaitForScan("OLDER");
        await WaitForScan("NEWER");

        var computers = await Client.GetComputersAsync();
        Assert.Equal((1, 0), (computers.Single(c => c.Name == "OLDER").Outdated, computers.Single(c => c.Name == "NEWER").Outdated));

        var detail = await Client.GetComputerAsync("OLDER");
        var outdated = Assert.Single(detail.Outdated!);   // the user's own copy doesn't count: the package can't update it
        Assert.Equal(("Chrome", "132.0", "131.0.6778.86"), (outdated.Package, outdated.PackageVersion, outdated.Installed));

        var update = Assert.Single(await Client.GetUpdatesNeededAsync());
        Assert.Equal(("Chrome", "132.0"), (update.Package, update.PackageVersion));
        var older = Assert.Single(update.Computers);
        Assert.Equal(("OLDER", "131.0.6778.86"), (older.Computer, older.Installed));

        var software = Assert.Single(await Client.GetSoftwareAsync("chrome"));
        Assert.Equal(("Chrome", "132.0", 1), (software.Package, software.PackageVersion, software.Outdated));

        // Deploying the package rescans the computers it worked on.
        Host("OLDER").Inventory.Software.Clear();
        Host("OLDER").Inventory.Software.Add(new SoftwareItem { Name = "Google Chrome", Version = "132.0" });
        var scansBefore = Host("OLDER").Scans;
        var started = await Client.StartDeploymentAsync(new DeploymentRequest("Chrome", new TargetQuery(["OLDER"])));
        for (var i = 0; i < 500 && (await Client.GetDeploymentAsync(started.Id)).Summary.State != DeploymentStates.Completed; i++)
        {
            await Task.Delay(20);
        }
        for (var i = 0; i < 500 && Host("OLDER").Scans == scansBefore; i++)
        {
            await Task.Delay(20);
        }
        await Inventory.WaitForScansAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(await Client.GetUpdatesNeededAsync());
        Assert.Equal(0, (await Client.GetComputersAsync()).Single(c => c.Name == "OLDER").Outdated);
    }

    [Fact]
    public async Task A_deployment_skipped_as_already_up_to_date_also_rescans()
    {
        await Client.AddComputersAsync(new AddComputersRequest(["PC1", "PC2"]));
        await WaitForScan("PC1");
        await WaitForScan("PC2");
        var before = (Host("PC1").Scans, Host("PC2").Scans);

        // Updated some other way since the last scan, so the package skipped it; PC2 was offline.
        Inventory.AfterDeployment(new DeploymentRecord
        {
            Package = "Chrome",
            Results = [new TargetResult { Computer = "PC1", Status = RunStatus.Skipped }, new TargetResult { Computer = "PC2", Status = RunStatus.Offline }],
        });
        for (var i = 0; i < 500 && Host("PC1").Scans == before.Item1; i++)
        {
            await Task.Delay(20);
        }
        await Inventory.WaitForScansAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((before.Item1 + 1, before.Item2), (Host("PC1").Scans, Host("PC2").Scans));
    }

    [Fact]
    public async Task Settings_are_checked_and_kept()
    {
        var settings = await Client.GetInventorySettingsAsync();
        Assert.Equal(24, settings.ScanEveryHours);

        settings.ScanEveryHours = 12;
        settings.Scanners = ["software", "Disks"];
        settings.CustomScanners = [new CustomScanner { Name = "Licence", Type = "registry", Path = @"HKLM:\SOFTWARE\Contoso" }];
        var saved = await Client.SaveInventorySettingsAsync(settings);
        Assert.Equal([Scanners.Software, Scanners.Disks], saved.Scanners);
        Assert.Equal(CustomScannerTypes.Registry, saved.CustomScanners.Single().Type);
        Assert.Equal(12, (await Client.GetInventorySettingsAsync()).ScanEveryHours);

        settings.CustomScanners = [new CustomScanner { Name = "Script", Type = "PowerShell" }];
        var ex = await Assert.ThrowsAsync<ServerException>(() => Client.SaveInventorySettingsAsync(settings));
        Assert.Equal("The custom scanner 'Script' needs a script.", ex.Message);

        // The chosen scanners and custom scanners are what the runner is asked for.
        Host("PC5").Inventory.RegistryValues[@"HKLM:\SOFTWARE\Contoso"] = [new("Key", "ABC")];
        settings.CustomScanners = [new CustomScanner { Name = "Licence", Type = "Registry", Path = @"HKLM:\SOFTWARE\Contoso" }];
        await Client.SaveInventorySettingsAsync(settings);
        await Client.AddComputersAsync(new AddComputersRequest(["PC5"]));
        await WaitForScan("PC5");
        var report = (await Client.GetComputerAsync("PC5")).Report!;
        Assert.Equal([Scanners.Software, Scanners.Disks], report.Scanners);
        Assert.Equal("ABC", report.Custom.Single().Value);
    }

    [Fact]
    public async Task Active_Directory_adds_and_removes_computers()
    {
        _directory.Computers.AddRange(["AD-1", "AD-2"]);
        var settings = await Client.GetInventorySettingsAsync();
        settings.ActiveDirectory = [new DirectorySync { SearchBase = "OU=Labs,DC=contoso,DC=com", RemoveMissing = true }];
        settings.SyncEveryHours = 0;
        await Client.SaveInventorySettingsAsync(settings);

        var first = await Client.SyncActiveDirectoryAsync();
        Assert.Equal(["AD-1", "AD-2"], first.Added);
        Assert.Equal("OU=Labs,DC=contoso,DC=com", _directory.LastQuery!.SearchBase);

        _directory.Computers.Remove("AD-2");
        await Client.AddComputersAsync(new AddComputersRequest(["BY-HAND"], Scan: false));
        var second = await Client.SyncActiveDirectoryAsync();
        Assert.Empty(second.Added);
        Assert.Equal(["AD-2"], second.Removed);
        Assert.Equal(["AD-1", "BY-HAND"], (await Client.GetComputersAsync()).Select(c => c.Name));
    }

    [Fact]
    public async Task Wake_on_LAN_uses_the_scanned_network_cards()
    {
        await Client.AddComputersAsync(new AddComputersRequest(["PC7"]));
        await WaitForScan("PC7");
        await Client.AddComputersAsync(new AddComputersRequest(["NEVER"], Scan: false));

        var result = await Client.WakeAsync(["PC7", "NEVER"]);

        Assert.Equal(["PC7"], result.Sent);
        Assert.Equal(["NEVER"], result.NoAddress);
        Assert.Equal(["00-11-22-33-44-55"], _wake.Sent.Single());
    }

    [Fact]
    public async Task Removing_and_notes()
    {
        await Client.AddComputersAsync(new AddComputersRequest(["PC8", "PC9"], Scan: false));
        await Client.SetComputerNotesAsync("pc8", "Room 12, under the desk");
        Assert.Equal("Room 12, under the desk", (await Client.GetComputerAsync("PC8")).Computer.Notes);

        await Client.RemoveComputersAsync(["PC9"]);

        Assert.Equal(["PC8"], (await Client.GetComputersAsync()).Select(c => c.Name));
        Assert.Equal(404, (await Assert.ThrowsAsync<ServerException>(() => Client.GetComputerAsync("PC9"))).StatusCode);
    }

    [Fact]
    public async Task Fields_describe_the_rule_editor()
    {
        var fields = await Client.GetInventoryFieldsAsync();
        var app = Assert.Single(fields, f => f.Name == InventoryFields.Application);
        Assert.Equal(["Installed", "NotInstalled"], app.Operators.Select(o => o.Name));
        var online = Assert.Single(fields, f => f.Name == "Online");
        Assert.False(online.Operators.First().TakesValue);
        Assert.Equal("GB", fields.Single(f => f.Name == "Memory").Unit);
    }

    [Fact]
    public void Magic_packets_repeat_the_address()
    {
        var packet = WakeOnLan.Packet("00:11:22:AA:BB:CC")!;
        Assert.Equal(102, packet.Length);
        Assert.All(packet[..6], b => Assert.Equal(0xFF, b));
        Assert.Equal(new byte[] { 0x00, 0x11, 0x22, 0xAA, 0xBB, 0xCC }, packet[96..]);
        Assert.Null(WakeOnLan.Packet("not a mac"));
    }

    private sealed class FakeWake : IWakeOnLan
    {
        public List<IReadOnlyList<string>> Sent { get; } = [];

        public void Send(IReadOnlyList<string> macAddresses, IReadOnlyList<string> addresses) => Sent.Add(macAddresses);
    }

    private sealed class FakeDirectory : IDirectoryLookup
    {
        public List<string> Computers { get; } = [];
        public DirectoryQuery? LastQuery { get; private set; }

        public IReadOnlyList<string> FindComputers(DirectoryQuery query)
        {
            LastQuery = query;
            return [.. Computers];
        }

        public IReadOnlyList<DirectoryItem> Children(string? parentDistinguishedName) => [];
        public IReadOnlyList<DirectoryItem> Search(string text) => [];
        public IReadOnlyList<string> ComputersIn(string distinguishedName, string kind, bool includeDisabled) => [];
    }
}
