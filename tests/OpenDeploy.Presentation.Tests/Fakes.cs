using OpenDeploy.Client;
using OpenDeploy.Presentation;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Presentation.Tests;

/// <summary>An in-memory OpenDeploy Server.</summary>
internal sealed partial class FakeServer : IOpenDeployServer
{
    public bool Down { get; set; }

    public ServerStatus Status { get; set; } = new("0.1.0", "DEPLOY01", @"CONTOSO\svc-opendeploy", @"C:\ProgramData\OpenDeploy", 0);

    public List<PackageSummary> Packages { get; } =
    [
        new("7-Zip", "24.09", 1, "winget", "7zip.7zip", "File archiver", @"C:\p\7-Zip", "2026-12-01"),
        new("Notepad++", "8.7", 1, "winget", "Notepad++.Notepad++", "Text editor", @"C:\p\Notepad++"),
        new("Printer drivers", null, 3, null, null, "HP and Canon", @"C:\p\Printer drivers"),
    ];

    public Dictionary<string, List<string>> Problems { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<DeploymentSummary> Deployments { get; } = [];

    public Dictionary<string, DeploymentView> Views { get; } = [];

    public List<DeploymentRequest> Started { get; } = [];

    public List<string> Cancelled { get; } = [];

    public List<ImportRequest> Imports { get; } = [];

    public List<string> Directory { get; } = ["LAB-01", "LAB-02"];

    public List<TargetQuery> Resolved { get; } = [];

    public List<UpdateView> UpdateViews { get; } = [];

    public int StatusCalls { get; private set; }

    /// <summary>Thrown by every call, e.g. an untrusted certificate.</summary>
    public Exception? Fail { get; set; }

    private T Ok<T>(T value) => Fail is not null ? throw Fail : Down ? throw new ServerUnavailableException(new IOException("pipe")) : value;

    private Task<T> Reply<T>(T value) => Task.FromResult(Ok(value));

    public Task<ServerStatus> GetStatusAsync(CancellationToken ct = default)
    {
        StatusCalls++;
        return Reply(Status with { RunningDeployments = Deployments.Count(d => d.State == DeploymentStates.Running) });
    }

    public Task<List<PackageSummary>> GetPackagesAsync(CancellationToken ct = default) => Reply(Packages.ToList());

    public Task<PackageDetail> GetPackageAsync(string name, CancellationToken ct = default)
    {
        var p = Packages.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new ServerException($"There's no package called '{name}'.", 404);
        return Reply(new PackageDetail(p.Name, p.Version, p.Description, null, p.Source, p.WinGetId, p.Updated,
            p.WinGetId is null ? [] : ["Architecture is x64"],
            [new StepDetail(1, "Install " + p.Name, "Install", true, "setup.msi", []), new StepDetail(2, "Tidy", "Command", false, "del x", ["Nobody is logged on"])],
            ["setup.msi"],
            Problems.GetValueOrDefault(p.Name) ?? []));
    }

    // ---- Package editing: package.yaml text and files, by package name ----

    public Dictionary<string, string> Yaml { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, Dictionary<string, byte[]>> PackageFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<PackageSaveRequest> Saves { get; } = [];

    public List<(string Package, string Path)> DeletedFiles { get; } = [];

    /// <summary>What the server says is wrong with a package after saving.</summary>
    public Func<string, List<string>> ProblemsAfterSave { get; set; } = _ => [];

    public Task<PackageSource> GetPackageSourceAsync(string name, CancellationToken ct = default)
    {
        var p = Packages.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new ServerException($"There's no package called '{name}'.", 404);
        var yaml = Yaml.GetValueOrDefault(p.Name) ??
            $"Name: {p.Name}\nVersion: '{p.Version}'\nSteps:\n  - Name: Install {p.Name}\n    Type: Install\n    File: setup.msi\n";
        var files = PackageFiles.TryGetValue(p.Name, out var f) ? f : new Dictionary<string, byte[]> { ["setup.msi"] = new byte[2048] };
        PackageFiles[p.Name] = files;
        return Reply(new PackageSource(p.Name, yaml, [.. files.Select(x => new PackageFileView(x.Key, x.Value.Length))], ProblemsAfterSave(p.Name)));
    }

    public Task<PackageSaved> SavePackageAsync(PackageSaveRequest request, CancellationToken ct = default)
    {
        Ok(0);
        Saves.Add(request);
        var def = OpenDeploy.Core.Packages.PackageYaml.Parse(request.Yaml);
        if (Packages.Any(p => p.Name.Equals(def.Name, StringComparison.OrdinalIgnoreCase) && !p.Name.Equals(request.OldName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ServerException($"There's already a package called '{def.Name}'.", 400);
        }
        if (request.OldName is { } old)
        {
            Packages.RemoveAll(p => p.Name.Equals(old, StringComparison.OrdinalIgnoreCase));
            if (PackageFiles.Remove(old, out var moved))
            {
                PackageFiles[def.Name] = moved;
            }
            Yaml.Remove(old);
        }
        Packages.Add(new PackageSummary(def.Name, def.Version, def.Steps.Count, def.Source, def.WinGetId, def.Description, "x"));
        Yaml[def.Name] = request.Yaml;
        PackageFiles.TryAdd(def.Name, []);
        return Reply(new PackageSaved(def.Name, ProblemsAfterSave(def.Name)));
    }

    public async Task<PackageSaved> CopyPackageAsync(string name, string newName, CancellationToken ct = default)
    {
        var source = await GetPackageSourceAsync(name, ct);
        var yaml = source.Yaml.Replace($"Name: {source.Name}", $"Name: {newName}", StringComparison.Ordinal);
        var saved = await SavePackageAsync(new PackageSaveRequest(yaml, null), ct);
        PackageFiles[newName] = new Dictionary<string, byte[]>(PackageFiles[name]);
        return saved;
    }

    public Task DeletePackageAsync(string name, CancellationToken ct = default)
    {
        Ok(0);
        if (Packages.RemoveAll(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) == 0)
        {
            throw new ServerException($"There's no package called '{name}'.", 404);
        }
        return Task.CompletedTask;
    }

    public async Task<PackageFileView> UploadPackageFileAsync(string name, string path, Stream content, CancellationToken ct = default)
    {
        Ok(0);
        using var copy = new MemoryStream();
        await content.CopyToAsync(copy, ct);
        PackageFiles[name][path] = copy.ToArray();
        return new PackageFileView(path, copy.Length);
    }

    public Task DeletePackageFileAsync(string name, string path, CancellationToken ct = default)
    {
        Ok(0);
        DeletedFiles.Add((name, path));
        PackageFiles[name].Remove(path);
        return Task.CompletedTask;
    }

    public List<GroupView> GroupList { get; } = [];

    public Task<List<GroupView>> GetGroupsAsync(CancellationToken ct = default) => Reply(GroupList.ToList());

    public Task<GroupView> SaveGroupAsync(GroupSave group, CancellationToken ct = default)
    {
        Ok(0);
        if (GroupList.Any(g => g.Name.Equals(group.Name, StringComparison.OrdinalIgnoreCase) && !g.Name.Equals(group.OldName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ServerException($"There's already a folder called '{group.Name}'.", 400);
        }
        var at = GroupList.FindIndex(g => g.Name.Equals(group.OldName ?? group.Name, StringComparison.OrdinalIgnoreCase));
        var view = new GroupView(group.Name, group.Description, group.Packages, group.ContinueAfterFailure, [], group.Parent);
        if (at >= 0)
        {
            GroupList[at] = view;
        }
        else
        {
            GroupList.Add(view);
        }
        // A package lives in one folder; folders inside a renamed one follow it.
        for (var i = 0; i < GroupList.Count; i++)
        {
            var g = GroupList[i];
            if (ReferenceEquals(g, view))
            {
                continue;
            }
            var parent = group.OldName is not null && group.OldName.Equals(g.Parent, StringComparison.OrdinalIgnoreCase) ? group.Name : g.Parent;
            GroupList[i] = g with { Packages = [.. g.Packages.Where(p => !group.Packages.Contains(p, StringComparer.OrdinalIgnoreCase))], Parent = parent };
        }
        return Reply(view);
    }

    public Task DeleteGroupAsync(string name, CancellationToken ct = default)
    {
        Ok(0);
        var gone = GroupList.Single(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        GroupList.Remove(gone);
        for (var i = 0; i < GroupList.Count; i++)
        {
            var g = GroupList[i];
            if (gone.Name.Equals(g.Parent, StringComparison.OrdinalIgnoreCase))
            {
                GroupList[i] = g with { Parent = gone.Parent };
            }
            else if (gone.Parent is not null && g.Name.Equals(gone.Parent, StringComparison.OrdinalIgnoreCase))
            {
                GroupList[i] = g with { Packages = [.. g.Packages, .. gone.Packages] };
            }
        }
        return Task.CompletedTask;
    }

    public List<FolderMove> Moves { get; } = [];

    public Task MoveToFolderAsync(FolderMove move, CancellationToken ct = default)
    {
        Ok(0);
        Moves.Add(move);
        for (var i = 0; i < GroupList.Count; i++)
        {
            var g = GroupList[i];
            var packages = g.Packages.Where(p => !move.Packages.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
            if (g.Name.Equals(move.Folder, StringComparison.OrdinalIgnoreCase))
            {
                var before = move.Before is null ? -1 : packages.FindIndex(p => p.Equals(move.Before, StringComparison.OrdinalIgnoreCase));
                packages.InsertRange(before < 0 ? packages.Count : before, move.Packages);
            }
            var parent = move.Folders.Contains(g.Name, StringComparer.OrdinalIgnoreCase) ? move.Folder : g.Parent;
            GroupList[i] = g with { Packages = packages, Parent = parent };
        }
        return Task.CompletedTask;
    }

    /// <summary>What the server says changed when groups became folders.</summary>
    public List<string> FolderNotes { get; } = [];

    public Task<List<string>> GetFolderNotesAsync(CancellationToken ct = default) => Reply(FolderNotes.ToList());

    public Task ClearFolderNotesAsync(CancellationToken ct = default)
    {
        FolderNotes.Clear();
        return Task.CompletedTask;
    }

    // A small domain: an OU with two computers (one disabled) and a group of lab PCs.
    private const string Domain = "DC=contoso,DC=com";
    private const string Ou = "OU=Workstations," + Domain;
    private const string Lab = "CN=Lab PCs,OU=Groups," + Domain;

    public static readonly DirectoryItemView[] AdItems =
    [
        new("contoso.com", Domain, "Domain", null, false, true),
        new("Workstations", Ou, "OU", null, false, true),
        new("Lab PCs", Lab, "Group", null, false, false),
        new("PC-001", "CN=PC-001," + Ou, "Computer", "pc-001.contoso.com", false, false),
        new("PC-OLD", "CN=PC-OLD," + Ou, "Computer", "pc-old.contoso.com", true, false),
    ];

    public List<DirectoryComputersRequest> Expanded { get; } = [];

    public Task<List<DirectoryItemView>> GetDirectoryChildrenAsync(string? parent, CancellationToken ct = default) => Reply(parent switch
    {
        null => new List<DirectoryItemView> { AdItems[0] },
        Domain => [AdItems[1], AdItems[2]],
        Ou => [AdItems[3], AdItems[4]],
        _ => [],
    });

    public Task<List<DirectoryItemView>> SearchDirectoryAsync(string text, CancellationToken ct = default) =>
        Reply(AdItems.Skip(1).Where(i => i.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList());

    public Task<List<string>> GetDirectoryComputersAsync(DirectoryComputersRequest request, CancellationToken ct = default)
    {
        Expanded.Add(request);
        return Reply(request.Items.SelectMany(i => i.Kind switch
        {
            "Computer" => [AdItems.Single(a => a.DistinguishedName == i.DistinguishedName).DnsName!],
            "Group" => new[] { "lab-01.contoso.com", "lab-02.contoso.com" },
            _ => AdItems.Where(a => a.Kind == "Computer" && (request.IncludeDisabled || !a.Disabled)).Select(a => a.DnsName!),
        }).ToList());
    }

    public Task<List<string>> ValidatePackageAsync(string name, CancellationToken ct = default) => Reply(Problems.GetValueOrDefault(name) ?? []);

    public Task<List<string>> ResolveTargetsAsync(TargetQuery query, CancellationToken ct = default)
    {
        Resolved.Add(query);
        return Reply(Directory.ToList());
    }

    public Task<DeploymentStarted> StartDeploymentAsync(DeploymentRequest request, CancellationToken ct = default)
    {
        Ok(0);
        var group = request.Group is null ? null : GroupList.Single(g => g.Name.Equals(request.Group, StringComparison.OrdinalIgnoreCase));
        IReadOnlyList<string> names = group is not null ? FolderTree.PackagesIn(GroupList, group.Name) : request.Packages ?? [request.Package!];
        foreach (var name in names)
        {
            if (!Packages.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ServerException($"There's no package called '{name}'.", 404);
            }
            if (Problems.ContainsKey(name))
            {
                throw new ServerException("The package has problems.", 400);
            }
        }
        Started.Add(request);
        var id = $"run{Started.Count}";
        var computers = request.Targets.Computers ?? [];
        var label = group?.Name ?? string.Join(" + ", names);
        var summary = new DeploymentSummary(id, label, "1.0", DateTimeOffset.Now, null, DeploymentStates.Running, "me", computers.Count, 0, 0, 0, 0, 0, 0, names);
        Deployments.Add(summary);
        Views[id] = new DeploymentView(summary, [.. computers.Select(c => new TargetView(c, "Copying files", null, false, null, []))]);
        return Reply(new DeploymentStarted(id, computers.Count));
    }

    public Task<List<DeploymentSummary>> GetDeploymentsAsync(int last = 50, CancellationToken ct = default) => Reply(Deployments.ToList());

    public Task<DeploymentView> GetDeploymentAsync(string id, CancellationToken ct = default) =>
        Views.TryGetValue(id, out var v) ? Reply(v) : throw new ServerException("No such deployment.", 404);

    public Task CancelDeploymentAsync(string id, CancellationToken ct = default)
    {
        Ok(0);
        Cancelled.Add(id);
        return Task.CompletedTask;
    }

    public Task<List<PopularView>> GetPopularAsync(CancellationToken ct = default) => Reply<List<PopularView>>(
    [
        new("7zip.7zip", "7-Zip", "Utilities"),
        new("Mozilla.Firefox", "Firefox", "Browsers"),
        new("Google.Chrome", "Google Chrome", "Browsers"),
    ]);

    /// <summary>What a search of WinGet finds.</summary>
    public LibrarySearchResult SearchResult { get; set; } = new([], 0, 16000, null, null);

    public List<string> Searches { get; } = [];

    public Task<LibrarySearchResult> SearchLibraryAsync(string text, int max = 200, CancellationToken ct = default)
    {
        Searches.Add(text);
        return Reply(SearchResult);
    }

    /// <summary>Package details by ID; an unknown ID is "not found".</summary>
    public Dictionary<string, LibraryDetailsView> Details { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<(string Id, string Architecture, string PreferType)> DetailRequests { get; } = [];

    public Task<LibraryDetailsView> GetLibraryDetailsAsync(string id, string architecture, string preferType, CancellationToken ct = default)
    {
        DetailRequests.Add((id, architecture, preferType));
        return Details.TryGetValue(id, out var d) ? Reply(d) : throw new ServerException($"WinGet package '{id}' wasn't found.", 404);
    }

    public List<PdqImportRequest> PdqImports { get; } = [];

    public List<ExportRequest> Exports { get; } = [];

    public List<ArchiveImportRequest> ArchiveImports { get; } = [];

    public async Task<List<string>> ExportAsync(ExportRequest request, Stream destination, CancellationToken ct = default)
    {
        Ok(0);
        Exports.Add(request);
        await destination.WriteAsync("PK fake"u8.ToArray(), ct);
        return request.IncludeFiles ? [] : ["Hello: left out"];
    }

    public Task<ArchiveUploaded> UploadImportAsync(Stream archive, CancellationToken ct = default)
    {
        using var reader = new StreamReader(archive);
        var names = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length == 0)
        {
            throw new ServerException("This isn't an OpenDeploy export.", 400);
        }
        return Reply(new ArchiveUploaded("0123456789abcdef0123456789abcdef",
            new ImportPreview([.. names.Select(n => new ImportPreviewPackage(n, null, ["Install x.msi"], Packages.Any(p => p.Name == n), [], [], []))],
                [new ImportPreviewGroup("Lab", [.. names], false)], []),
            IncludesFiles: true));
    }

    public Task<ImportSummary> ImportArchiveAsync(ArchiveImportRequest request, CancellationToken ct = default)
    {
        ArchiveImports.Add(request);
        foreach (var n in request.Only ?? [])
        {
            Packages.Add(new PackageSummary(n, null, 1, null, null, null, @"C:\p\" + n));
        }
        return Reply(new ImportSummary([.. request.Only ?? []], [], request.MakeGroups ? ["Lab"] : [], []));
    }

    public Task<ImportPreview> PreviewPdqImportAsync(PdqImportRequest request, CancellationToken ct = default)
    {
        var read = request.Exports.Select(x => OpenDeploy.Core.Import.PdqImporter.Read(x, request.Repository)).ToList();
        var packages = read.SelectMany(r => r.Packages).ToList();
        return Reply(new ImportPreview(
            [.. packages.Select(p => new ImportPreviewPackage(p.Definition.Name, p.Folder, [.. p.Definition.Steps.Select(PackageText.Step)],
                Packages.Any(x => x.Name.Equals(p.Definition.Name, StringComparison.OrdinalIgnoreCase)), p.Adjusted, p.Check,
                p.Definition.Steps.Where(s => s.File?.Contains("missing", StringComparison.Ordinal) == true).Select(s => s.File!).ToList()))],
            [.. read.SelectMany(r => r.Groups()).Select(g => new ImportPreviewGroup(g.Name, g.Packages, false))],
            [.. read.SelectMany(r => r.Ignored)]));
    }

    public Task<ImportSummary> ImportPdqAsync(PdqImportRequest request, CancellationToken ct = default)
    {
        PdqImports.Add(request);
        var names = request.Only ?? [];
        foreach (var n in names)
        {
            Packages.Add(new PackageSummary(n, null, 1, null, null, null, @"C:\p\" + n));
        }
        return Reply(new ImportSummary([.. names], [], ["Lab"], []));
    }

    public Task<List<ImportResult>> ImportAsync(ImportRequest request, CancellationToken ct = default)
    {
        Imports.Add(request);
        var results = request.Ids.Select(id => id == "Bad.Id"
            ? new ImportResult(id, false, null, null, "Not found in WinGet.")
            : new ImportResult(id, true, id.Split('.')[^1], "1.0", null)).ToList();
        foreach (var r in results.Where(r => r.Ok))
        {
            Packages.Add(new PackageSummary(r.Package!, "1.0", 1, "winget", r.Id, null, "x"));
        }
        return Reply(results);
    }

    public Task<List<UpdateView>> CheckUpdatesAsync(CancellationToken ct = default) => Reply(UpdateViews.ToList());

    public Task<List<UpdateView>> UpdateAsync(IReadOnlyList<string> packageNames, CancellationToken ct = default) =>
        Reply(UpdateViews.Where(u => packageNames.Contains(u.Name)).Select(u => u with { Updated = true, Current = u.Latest }).ToList());

    /// <summary>Moves a deployment on: sets its targets and summary.</summary>
    public void Progress(string id, string state, params TargetView[] targets)
    {
        var i = Deployments.FindIndex(d => d.Id == id);
        var s = Deployments[i] with
        {
            State = state,
            Done = targets.Count(t => t.State is "Success" or "Failed" or "Offline"),
            Success = targets.Count(t => t.State == "Success"),
            Failed = targets.Count(t => t.State == "Failed"),
            Offline = targets.Count(t => t.State == "Offline"),
        };
        Deployments[i] = s;
        Views[id] = new DeploymentView(s, targets);
    }
}

/// <summary>Records what would have been shown, and answers questions and dialogs.</summary>
internal sealed class FakeUi : IUserInterface
{
    public List<(string Text, MessageKind Kind)> Messages { get; } = [];

    public string? Copied { get; private set; }

    public void CopyText(string text) => Copied = text;

    public List<string> Questions { get; } = [];

    public bool Answer { get; set; } = true;

    public string? File { get; set; }

    public List<string> Opened { get; } = [];

    /// <summary>What a dialog does while it's open; return true for OK.</summary>
    public Func<DialogViewModel, bool> OnDialog { get; set; } = _ => false;

    public void ShowMessage(string text, string title = "OpenDeploy", MessageKind kind = MessageKind.Information) => Messages.Add((text, kind));

    public bool Confirm(string text, string title)
    {
        Questions.Add(text);
        return Answer;
    }

    public string? PickFile(string title, string filter) => File;

    public string? SaveTo { get; set; }

    public string? SaveFile(string title, string filter, string suggestedName)
    {
        SuggestedNames.Add(suggestedName);
        return SaveTo;
    }

    public List<string> SuggestedNames { get; } = [];

    public List<string> FilesToPick { get; } = [];

    public IReadOnlyList<string> PickFiles(string title, string filter) => [.. FilesToPick];

    public bool ShowDialog(DialogViewModel dialog)
    {
        var result = false;
        dialog.CloseRequested += (_, ok) => result = ok;
        var answered = OnDialog(dialog);
        return answered || result;
    }

    public void Open(string pathOrUrl) => Opened.Add(pathOrUrl);

    public List<string> Ran { get; } = [];

    public void Run(string program, string arguments) => Ran.Add($"{program} {arguments}");
}
