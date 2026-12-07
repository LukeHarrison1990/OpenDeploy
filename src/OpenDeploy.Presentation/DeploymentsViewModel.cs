using System.Collections.ObjectModel;
using System.Globalization;
using OpenDeploy.Client;
using OpenDeploy.Protocol;

namespace OpenDeploy.Presentation;

/// <summary>
/// The Deployments screen: running and past deployments, each one's computers, and each
/// computer's steps and output. Refreshes in place while deployments run, so the
/// selection doesn't jump.
/// </summary>
public sealed class DeploymentsViewModel : ObservableObject
{
    private readonly Session _session;
    private readonly Func<DeploySelection?, IReadOnlyList<string>?, Task> _deploy;
    private DeploymentRow? _selected;
    private TargetRow? _selectedTarget;
    private StepRow? _selectedStep;
    private DeploymentView? _view;
    private int _loadVersion;
    private Task _selectedLoad = Task.CompletedTask;

    public DeploymentsViewModel(Session session, Func<DeploySelection?, IReadOnlyList<string>?, Task> deploy)
    {
        _session = session;
        _deploy = deploy;
        CancelCommand = new AsyncCommand(CancelAsync, () => _selected is { IsRunning: true } && _session.IsConnected);
        RedeployCommand = new AsyncCommand(RedeployAsync, () => RetryTargets.Count > 0 && _session.IsConnected);
        RedeploySelectedCommand = new AsyncCommand(() => Redeploy(SelectedComputers), () => _selected is not null && SelectedComputers.Count > 0 && _session.IsConnected);
        CopyNamesCommand = new Command(() => _session.Ui.CopyText(string.Join(Environment.NewLine, SelectedComputers)), () => SelectedComputers.Count > 0);
    }

    /// <summary>Deploys the same packages again to the selected computers (Ctrl+click and Shift+click select several).</summary>
    public AsyncCommand RedeploySelectedCommand { get; }

    /// <summary>Copies the selected computers' names, one per line.</summary>
    public Command CopyNamesCommand { get; }

    /// <summary>The computers selected in the results, in the list's order (or the current one).</summary>
    public IReadOnlyList<string> SelectedComputers
    {
        get
        {
            var rows = Targets.Where(t => t.IsSelected).Select(t => t.Computer).ToList();
            return rows.Count > 0 ? rows : _selectedTarget is null ? [] : [_selectedTarget.Computer];
        }
    }

    public ObservableCollection<DeploymentRow> Items { get; } = [];

    /// <summary>Raised when a deployment seen running has finished.</summary>
    public event EventHandler<DeploymentRow>? Finished;

    public ObservableCollection<TargetRow> Targets { get; } = [];

    public ObservableCollection<StepRow> Steps { get; } = [];

    public AsyncCommand CancelCommand { get; }

    public AsyncCommand RedeployCommand { get; }

    public bool AnyRunning => Items.Any(i => i.IsRunning);

    public DeploymentRow? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                _view = null;
                Targets.Clear();
                SelectedTarget = null;
                OnPropertyChanged(nameof(TargetsTitle));
                _selectedLoad = LoadSelectedAsync();
            }
        }
    }

    public TargetRow? SelectedTarget
    {
        get => _selectedTarget;
        set
        {
            if (Set(ref _selectedTarget, value))
            {
                ShowSteps();
                OnPropertyChanged(nameof(StepsTitle));
            }
        }
    }

    public StepRow? SelectedStep
    {
        get => _selectedStep;
        set
        {
            if (Set(ref _selectedStep, value))
            {
                OnPropertyChanged(nameof(Output));
            }
        }
    }

    public string TargetsTitle => _selected is null ? "Computers" : $"Computers in {_selected.Package} ({_selected.StartedText})";

    public string StepsTitle => _selectedTarget is null ? "Steps" : $"Steps on {_selectedTarget.Computer}";

    /// <summary>The selected step's output, or the computer's detail if no step is selected.</summary>
    public string Output => _selectedStep is not null
        ? string.Join("\n\n", new[] { _selectedStep.Message, _selectedStep.Output }.Where(t => !string.IsNullOrWhiteSpace(t))) is { Length: > 0 } text
            ? text
            : "(This step didn't write any output.)"
        : _selectedTarget?.Detail ?? string.Empty;

    /// <summary>Computers in the selected deployment that failed or were offline.</summary>
    public IReadOnlyList<string> RetryTargets => _view is null || _selected is { IsRunning: true }
        ? []
        : [.. _view.Targets.Where(t => t.State is RunStatus.Failed or RunStatus.Offline or RunStatus.Cancelled).Select(t => t.Computer)];

    public string RedeployText => RetryTargets.Count == 0 ? "Redeploy to failed / offline" : $"Redeploy to {Format.Count(RetryTargets.Count, "failed / offline computer")}";

    /// <summary>Reloads the list (and the selected deployment), optionally selecting one.</summary>
    public async Task LoadAsync(string? select = null)
    {
        var list = await _session.Server.GetDeploymentsAsync(100).ConfigureAwait(true);
        Merge(list);
        if (select is not null && Items.FirstOrDefault(i => i.Id == select) is { } row)
        {
            Selected = row;
            await _selectedLoad.ConfigureAwait(true);
        }
        else if (_selected is not null)
        {
            await LoadSelectedAsync().ConfigureAwait(true);
        }
        OnPropertyChanged(nameof(AnyRunning));
    }

    /// <summary>Called every few seconds: refreshes while anything is running.</summary>
    public async Task TickAsync()
    {
        if (!AnyRunning)
        {
            return;
        }
        await _session.RunQuietlyAsync(() => LoadAsync()).ConfigureAwait(true);
    }

    private void Merge(IReadOnlyList<DeploymentSummary> list)
    {
        var byId = Items.ToDictionary(i => i.Id);
        var wanted = list.OrderByDescending(d => d.Started).ToList();
        var finished = new List<DeploymentRow>();
        for (var i = 0; i < wanted.Count; i++)
        {
            if (byId.Remove(wanted[i].Id, out var row))
            {
                var wasRunning = row.IsRunning;
                row.Update(wanted[i]);
                if (wasRunning && !row.IsRunning)
                {
                    finished.Add(row);
                }
                var at = Items.IndexOf(row);
                if (at != i)
                {
                    Items.Move(at, i);
                }
            }
            else
            {
                Items.Insert(i, new DeploymentRow(wanted[i]));
            }
        }
        foreach (var gone in byId.Values)
        {
            if (gone == _selected)
            {
                Selected = null;
            }
            Items.Remove(gone);
        }
        foreach (var row in finished)
        {
            Finished?.Invoke(this, row);
        }
    }

    private async Task LoadSelectedAsync()
    {
        var version = ++_loadVersion;
        var id = _selected?.Id;
        if (id is null)
        {
            return;
        }
        DeploymentView? view = null;
        await _session.RunQuietlyAsync(async () => view = await _session.Server.GetDeploymentAsync(id).ConfigureAwait(true)).ConfigureAwait(true);
        if (view is null || version != _loadVersion || _selected?.Id != id)
        {
            return;
        }
        _view = view;
        _selected.Update(view.Summary);

        var byName = Targets.ToDictionary(t => t.Computer, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < view.Targets.Count; i++)
        {
            var t = view.Targets[i];
            if (byName.Remove(t.Computer, out var row))
            {
                row.Update(t);
                var at = Targets.IndexOf(row);
                if (at != i)
                {
                    Targets.Move(at, i);
                }
            }
            else
            {
                Targets.Insert(i, new TargetRow(t));
            }
        }
        foreach (var gone in byName.Values)
        {
            Targets.Remove(gone);
        }
        ShowSteps();
        OnPropertyChanged(nameof(TargetsTitle));
        OnPropertyChanged(nameof(RetryTargets));
        OnPropertyChanged(nameof(RedeployText));
    }

    private void ShowSteps()
    {
        var steps = _selectedTarget?.View.Steps ?? [];
        var keep = _selectedStep?.Index;
        while (Steps.Count > steps.Count)
        {
            Steps.RemoveAt(Steps.Count - 1);
        }
        for (var i = 0; i < steps.Count; i++)
        {
            if (i < Steps.Count)
            {
                Steps[i].Update(steps[i]);
            }
            else
            {
                Steps.Add(new StepRow(steps[i]));
            }
        }
        _selectedStep = keep is null ? null : Steps.FirstOrDefault(s => s.Index == keep);
        OnPropertyChanged(nameof(SelectedStep));
        OnPropertyChanged(nameof(Output));
    }

    private async Task CancelAsync()
    {
        var row = _selected;
        if (row is null || !_session.Ui.Confirm(
                $"Cancel the deployment of {row.Package}?\n\nComputers part-way through a step will finish that step; nothing more will start.",
                "Cancel deployment"))
        {
            return;
        }
        if (await _session.RunAsync("Cancelling", () => _session.Server.CancelDeploymentAsync(row.Id)).ConfigureAwait(true))
        {
            await _session.RunQuietlyAsync(() => LoadAsync()).ConfigureAwait(true);
        }
    }

    private Task RedeployAsync() => Redeploy(RetryTargets);

    private Task Redeploy(IReadOnlyList<string> computers) => _deploy(_selected is null ? null : _selected.Packages.Count > 1
        ? new DeploySelection(_selected.Packages, _selected.Package) // may be a group's name
        : new DeploySelection([_selected.Packages[0]]), computers);
}

/// <summary>A deployment in the list.</summary>
public sealed class DeploymentRow(DeploymentSummary summary) : ObservableObject
{
    public DeploymentSummary Summary { get; private set; } = summary;

    public string Id => Summary.Id;

    public string Package => Summary.Package;

    /// <summary>The packages deployed, in order.</summary>
    public IReadOnlyList<string> Packages => Summary.Packages is { Count: > 0 } p ? p : [Summary.Package];

    public string PackagesText => Packages.Count > 1 ? string.Join(", ", Packages) : string.Empty;

    public string Version => Summary.PackageVersion ?? string.Empty;

    public bool IsRunning => Summary.State == DeploymentStates.Running;

    /// <summary>Running, Success, Warning, Offline or Failed: the worst result so far.</summary>
    public string Status => IsRunning ? DeploymentStates.Running
        : Summary.Failed > 0 ? RunStatus.Failed
        : Summary.Offline > 0 ? RunStatus.Offline
        : Summary.Warning > 0 ? RunStatus.Warning
        : RunStatus.Success;

    public string StartedText => Format.When(Summary.Started);

    public int Targets => Summary.Targets;

    public string DoneText => string.Create(CultureInfo.CurrentCulture, $"{Summary.Done}/{Summary.Targets}");

    public int Success => Summary.Success + Summary.Warning + Summary.Skipped;

    public int Failed => Summary.Failed;

    public int Offline => Summary.Offline;

    public string RunBy => Summary.RunBy ?? string.Empty;

    public void Update(DeploymentSummary summary)
    {
        if (summary != Summary)
        {
            Summary = summary;
            OnPropertyChanged(null);
        }
    }
}

/// <summary>A computer in a deployment.</summary>
public sealed class TargetRow(TargetView view) : ObservableObject, ISelectable
{
    public TargetView View { get; private set; } = view;

    public bool IsSelected { get; set; }

    public string Computer => View.Computer;

    public string Status => View.State;

    public string RebootText => View.RebootRequired ? "Yes" : string.Empty;

    public string DurationText => Format.Duration(View.DurationSeconds);

    public string Detail => View.Detail ?? string.Empty;

    public void Update(TargetView view)
    {
        if (!Same(view, View))
        {
            View = view;
            // Named one by one, so a list sorted by any of them re-sorts as results come in.
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(RebootText));
            OnPropertyChanged(nameof(DurationText));
            OnPropertyChanged(nameof(Detail));
        }
    }

    private static bool Same(TargetView a, TargetView b) =>
        a.State == b.State && a.Detail == b.Detail && a.RebootRequired == b.RebootRequired &&
        a.DurationSeconds == b.DurationSeconds && a.Steps.SequenceEqual(b.Steps);
}

/// <summary>A step on one computer.</summary>
public sealed class StepRow(StepView view) : ObservableObject
{
    public StepView View { get; private set; } = view;

    public int Index => View.Index;

    public int No => View.Index + 1;

    public string Name => View.Name;

    public string Package => View.Package ?? string.Empty;

    public string Type => View.Type;

    public string Status => View.Status;

    public string ExitCode => View.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    public string DurationText => Format.Duration(View.DurationSeconds);

    public string Message => View.Message ?? string.Empty;

    public string Output => View.Output ?? string.Empty;

    public void Update(StepView view)
    {
        if (view != View)
        {
            View = view;
            OnPropertyChanged(null);
        }
    }
}
