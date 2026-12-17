using OpenDeploy.Client;
using OpenDeploy.Core.Inventory;
using OpenDeploy.Protocol;

namespace OpenDeploy.Presentation.Tests;

/// <summary>The fake server's inventory: computers and saved collections in memory, worked out by the real rules.</summary>
internal sealed partial class FakeServer
{
    public List<ComputerView> InventoryComputers { get; } = [];

    public Dictionary<string, InventoryReport> Reports { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<CollectionDefinition> SavedCollections { get; } = [];

    public List<IReadOnlyList<string>> ScanRequests { get; } = [];

    public List<IReadOnlyList<string>> Woken { get; } = [];

    public List<IReadOnlyList<string>> RemovedComputers { get; } = [];

    public List<ChangeView> InventoryChanges { get; } = [];

    public InventorySettings InventorySettings { get; set; } = new();

    public Dictionary<string, string?> NotesSaved { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds a scanned computer.</summary>
    public ComputerView AddComputer(string name, Action<ComputerFacts>? facts = null, bool? online = true, string? activity = null, IEnumerable<SoftwareItem>? software = null)
    {
        var f = new ComputerFacts { OsName = "Windows 11 Pro", OsRelease = "23H2", OsVersion = "10.0.22631.4460", ProductType = "Workstation",
            Manufacturer = "Dell Inc.", Model = "OptiPlex 7010", MemoryBytes = 16L << 30, IpAddresses = ["10.0.0.5"], MacAddresses = ["00-11-22-33-44-55"],
            SystemDrive = "C:", SystemDriveSize = 256L << 30, SystemDriveFree = 64L << 30 };
        facts?.Invoke(f);
        var now = DateTimeOffset.Now;
        var view = new ComputerView(name, online, now, now, now, "Success", null, activity, "Added by hand", now.AddDays(-1), null, f);
        InventoryComputers.RemoveAll(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        InventoryComputers.Add(view);
        Reports[name] = new InventoryReport
        {
            Computer = name,
            Scanners = [.. Scanners.All],
            Software = [.. software ?? [new SoftwareItem { Name = "Google Chrome", Version = "131.0" }]],
            Hotfixes = [new HotfixItem { Id = "KB5044284", Description = "Security Update" }],
            Disks = [new DiskItem { Drive = "C:", SizeBytes = 256L << 30, FreeBytes = 64L << 30, BitLocker = "On" }],
        };
        f.SoftwareCount = Reports[name].Software.Count;
        return view;
    }

    public static readonly VersionCheckedPackage Chrome = new("Chrome", ["Google Chrome"], "131.0");

    private IReadOnlyList<OutdatedProgram> OutdatedOn(string computer) => Reports.TryGetValue(computer, out var r)
        ? OutdatedSoftware.Find(r.Software.Select(s => new InstalledProgram(s.Name, s.Version, s.Publisher, s.User)), [Chrome])
        : [];

    private ComputerView WithOutdated(ComputerView c) => c with { Outdated = OutdatedOn(c.Name).Count };

    public Task<List<UpdateNeededView>> GetUpdatesNeededAsync(CancellationToken ct = default)
    {
        var computers = InventoryComputers.SelectMany(c => OutdatedOn(c.Name).Select(o => new OutdatedComputerView(c.Name, o.Program, o.Installed, c.Online))).ToList();
        return Reply(computers.Count == 0 ? new List<UpdateNeededView>() : [new UpdateNeededView("Chrome", "131.0", ["Google Chrome"], computers)]);
    }

    private CollectionEvaluator Evaluator(params CollectionDefinition[] extra)
    {
        var subjects = InventoryComputers.Select(c => new RuleSubject
        {
            Computer = new ComputerRecord { Name = c.Name, Online = c.Online, LastScan = c.LastScan, ScanStatus = c.ScanStatus, Added = c.Added, Facts = c.Facts },
            Software = Reports.TryGetValue(c.Name, out var r) ? [.. r.Software.Select(s => new InstalledProgram(s.Name, s.Version, s.Publisher, s.User))] : [],
        }).ToList();
        var all = BuiltInCollections.Create([Chrome])
            .Concat(SavedCollections.Where(s => !extra.Any(e => e.Id == s.Id))).Concat(extra).ToList();
        return new CollectionEvaluator(subjects, all, DateTimeOffset.Now, [Chrome]);
    }

    public Task<InventoryStatus> GetInventoryStatusAsync(CancellationToken ct = default) => Reply(new InventoryStatus(
        InventoryComputers.Count, InventoryComputers.Count(c => c.Online == true), InventoryComputers.Count(c => c.Online == false),
        InventoryComputers.Count(c => c.Activity == "Queued"), InventoryComputers.Count(c => c.Activity == "Scanning"), null, null, null, true));

    public Task<List<ComputerView>> GetComputersAsync(string? collection = null, CancellationToken ct = default)
    {
        if (collection is null)
        {
            return Reply(InventoryComputers.Select(WithOutdated).OrderBy(c => c.Name).ToList());
        }
        var e = Evaluator();
        var members = e.Members(e.Find(collection)!.Id);
        return Reply(InventoryComputers.Where(c => members.Contains(c.Name)).Select(WithOutdated).OrderBy(c => c.Name).ToList());
    }

    public Task<ComputerDetailView> GetComputerAsync(string name, CancellationToken ct = default)
    {
        var c = InventoryComputers.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new ServerException($"{name} isn't in the inventory.", 404);
        var e = Evaluator();
        var inside = e.Collections.Where(x => x.Kind != CollectionKinds.Folder && e.Members(x.Id).Contains(c.Name)).Select(x => x.Name).ToList();
        return Reply(new ComputerDetailView(WithOutdated(c), Reports.GetValueOrDefault(c.Name),
            [.. InventoryChanges.Where(x => x.Computer.Equals(name, StringComparison.OrdinalIgnoreCase))], inside,
            [.. OutdatedOn(c.Name).Select(o => new OutdatedView(o.Program, o.Installed, o.User, o.Package, o.PackageVersion))]));
    }

    public Task<AddComputersResult> AddComputersAsync(AddComputersRequest request, CancellationToken ct = default)
    {
        Ok(0);
        var added = new List<string>();
        var already = new List<string>();
        foreach (var n in request.Computers)
        {
            if (InventoryComputers.Any(c => c.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
            {
                already.Add(n);
                continue;
            }
            InventoryComputers.Add(new ComputerView(n, null, null, null, null, null, null, request.Scan ? "Queued" : null, request.Source, DateTimeOffset.Now, null, null));
            added.Add(n);
        }
        return Reply(new AddComputersResult(added, already));
    }

    public Task RemoveComputersAsync(IReadOnlyList<string> computers, CancellationToken ct = default)
    {
        Ok(0);
        RemovedComputers.Add(computers);
        InventoryComputers.RemoveAll(c => computers.Contains(c.Name, StringComparer.OrdinalIgnoreCase));
        return Task.CompletedTask;
    }

    public Task SetComputerNotesAsync(string name, string? notes, CancellationToken ct = default)
    {
        Ok(0);
        NotesSaved[name] = notes;
        var i = InventoryComputers.FindIndex(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        InventoryComputers[i] = InventoryComputers[i] with { Notes = notes };
        return Task.CompletedTask;
    }

    public Task<ScanQueued> ScanAsync(IReadOnlyList<string> computers, CancellationToken ct = default)
    {
        Ok(0);
        ScanRequests.Add(computers);
        for (var i = 0; i < InventoryComputers.Count; i++)
        {
            if (computers.Contains(InventoryComputers[i].Name, StringComparer.OrdinalIgnoreCase))
            {
                InventoryComputers[i] = InventoryComputers[i] with { Activity = "Queued" };
            }
        }
        return Reply(new ScanQueued(computers.Count, []));
    }

    /// <summary>Pretends the queued scans finished.</summary>
    public void FinishScans()
    {
        for (var i = 0; i < InventoryComputers.Count; i++)
        {
            if (InventoryComputers[i].Activity is not null)
            {
                InventoryComputers[i] = InventoryComputers[i] with { Activity = null, LastAttempt = DateTimeOffset.Now.AddSeconds(i + 1), LastScan = DateTimeOffset.Now };
            }
        }
    }

    public Task<WakeResult> WakeAsync(IReadOnlyList<string> computers, CancellationToken ct = default)
    {
        Ok(0);
        Woken.Add(computers);
        var known = computers.Where(n => InventoryComputers.Any(c => c.Name == n && c.Facts is { MacAddresses.Count: > 0 })).ToList();
        return Reply(new WakeResult(known, [.. computers.Except(known)]));
    }

    public Task<List<CollectionView>> GetCollectionsAsync(CancellationToken ct = default)
    {
        var e = Evaluator();
        return Reply(e.Collections.Select(c => new CollectionView(c, e.Members(c.Id).Count, null)).ToList());
    }

    public Task<List<string>> GetCollectionMembersAsync(string collection, CancellationToken ct = default)
    {
        var e = Evaluator();
        return Reply(e.Members((e.Find(collection) ?? throw new ServerException("No such collection.", 404)).Id).Order().ToList());
    }

    public Task<CollectionPreview> PreviewCollectionAsync(CollectionDefinition collection, CancellationToken ct = default)
    {
        var problems = CollectionValidator.Validate(collection);
        if (problems.Count > 0)
        {
            return Reply(new CollectionPreview([], problems));
        }
        collection.Id = string.IsNullOrEmpty(collection.Id) ? "preview" : collection.Id;
        return Reply(new CollectionPreview([.. Evaluator(collection).Members(collection.Id).Order()], []));
    }

    public Task<CollectionView> SaveCollectionAsync(CollectionDefinition collection, CancellationToken ct = default)
    {
        Ok(0);
        var problems = CollectionValidator.Validate(collection);
        if (problems.Count > 0)
        {
            throw new ServerException(string.Join(" ", problems), 400);
        }
        if (string.IsNullOrEmpty(collection.Id))
        {
            collection.Id = "c" + (SavedCollections.Count + 1);
        }
        SavedCollections.RemoveAll(c => c.Id == collection.Id);
        SavedCollections.Add(collection);
        return Reply(new CollectionView(collection, Evaluator().Members(collection.Id).Count, null));
    }

    public Task DeleteCollectionAsync(string id, CancellationToken ct = default)
    {
        Ok(0);
        SavedCollections.RemoveAll(c => c.Id == id);
        return Task.CompletedTask;
    }

    public Task<List<FieldView>> GetInventoryFieldsAsync(CancellationToken ct = default) => Reply(InventoryFields.All.Select(f => new FieldView(f.Name, f.Label, f.Category, f.Type, f.Unit,
        [.. Operators.For(f.Type).Select(o => new OperatorView(o, Operators.Labels[o], !Operators.TakesNoValue(o)))])).ToList());

    public Task<List<SoftwareView>> GetSoftwareAsync(string? search = null, CancellationToken ct = default) => Reply(Reports
        .SelectMany(r => r.Value.Software.Select(s => (Computer: r.Key, s)))
        .Where(x => search is null || x.s.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
        .GroupBy(x => x.s.Name)
        .Select(g => new SoftwareView(g.Key, g.First().s.Publisher, g.Select(x => x.Computer).Distinct().Count(), [.. g.Select(x => x.s.Version ?? string.Empty).Distinct()],
            OutdatedSoftware.PackageFor(g.Key, [Chrome])?.Package, OutdatedSoftware.PackageFor(g.Key, [Chrome])?.Version,
            g.Count(x => OutdatedSoftware.Find([new InstalledProgram(x.s.Name, x.s.Version, null, null)], [Chrome]).Count > 0)))
        .ToList());

    public Task<List<SoftwareInstallView>> GetSoftwareInstallsAsync(string name, string? version = null, CancellationToken ct = default) => Reply(Reports
        .SelectMany(r => r.Value.Software.Where(s => s.Name == name).Select(s => new SoftwareInstallView(r.Key, s.Name, s.Version, s.User)))
        .ToList());

    public Task<List<ChangeView>> GetChangesAsync(string? computer = null, int days = 30, CancellationToken ct = default) =>
        Reply(InventoryChanges.Where(c => computer is null || c.Computer == computer).ToList());

    public Task<InventorySettings> GetInventorySettingsAsync(CancellationToken ct = default) => Reply(InventorySettings);

    public Task<InventorySettings> SaveInventorySettingsAsync(InventorySettings settings, CancellationToken ct = default)
    {
        Ok(0);
        InventorySettings = settings;
        return Reply(settings);
    }

    public Task<SyncResult> SyncActiveDirectoryAsync(CancellationToken ct = default) => Reply(new SyncResult(["AD-1"], [], []));

}
