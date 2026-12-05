using OpenDeploy.Client;
using OpenDeploy.Presentation;

namespace OpenDeploy.Presentation.Tests;

/// <summary>An in-memory OpenDeploy Server.</summary>
internal sealed class FakeServer : IOpenDeployServer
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

    private T Ok<T>(T value) => Down ? throw new ServerUnavailableException(new IOException("pipe")) : value;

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

    public Task<List<string>> ValidatePackageAsync(string name, CancellationToken ct = default) => Reply(Problems.GetValueOrDefault(name) ?? []);

    public Task<List<string>> ResolveTargetsAsync(TargetQuery query, CancellationToken ct = default)
    {
        Resolved.Add(query);
        return Reply(Directory.ToList());
    }

    public Task<DeploymentStarted> StartDeploymentAsync(DeploymentRequest request, CancellationToken ct = default)
    {
        Ok(0);
        if (!Packages.Any(p => p.Name.Equals(request.Package, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ServerException($"There's no package called '{request.Package}'.", 404);
        }
        if (Problems.ContainsKey(request.Package))
        {
            throw new ServerException("The package has problems.", 400);
        }
        Started.Add(request);
        var id = $"run{Started.Count}";
        var computers = request.Targets.Computers ?? [];
        var summary = new DeploymentSummary(id, request.Package, "1.0", DateTimeOffset.Now, null, DeploymentStates.Running, "me", computers.Count, 0, 0, 0, 0, 0, 0);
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

    public bool ShowDialog(DialogViewModel dialog)
    {
        var result = false;
        dialog.CloseRequested += (_, ok) => result = ok;
        var answered = OnDialog(dialog);
        return answered || result;
    }

    public void Open(string pathOrUrl) => Opened.Add(pathOrUrl);
}
