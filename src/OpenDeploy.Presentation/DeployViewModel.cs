using System.Globalization;
using OpenDeploy.Client;
using OpenDeploy.Core.Common;

namespace OpenDeploy.Presentation;

/// <summary>The Deploy dialog: the packages (or a group) to deploy, the computers, and options.</summary>
public sealed class DeployViewModel : DialogViewModel
{
    private readonly Session _session;
    private readonly Dictionary<string, PackageDetail?> _details = new(StringComparer.OrdinalIgnoreCase);
    private List<GroupView> _groups;
    private GroupView? _group;
    private bool _settingGroup;
    private string _targetsText = string.Empty;
    private string _throttleText = "8";
    private string _timeoutText = string.Empty;
    private string _rebootTimeoutText = "20";
    private bool _keepFiles;

    public DeployViewModel(Session session, IReadOnlyList<string> packages, IReadOnlyList<GroupView>? groups = null,
        DeploySelection? selection = null, IEnumerable<string>? computers = null)
    {
        _session = session;
        _groups = [.. groups ?? []];
        if (computers is not null)
        {
            _targetsText = string.Join(Environment.NewLine, computers);
        }
        Selection = new PackageListEditor(packages);
        Selection.Changed += (_, _) => OnSelectionChanged();
        AddFromFileCommand = new Command(AddFromFile);
        AddFromDirectoryCommand = new Command(AddFromDirectory);
        ClearCommand = new Command(() => TargetsText = string.Empty, () => _targetsText.Length > 0);
        DeployCommand = new AsyncCommand(DeployAsync, () => Selection.Count > 0 && Computers.Count > 0 && !HasProblems);
        SaveAsGroupCommand = new AsyncCommand(SaveAsGroupAsync, () => Selection.Count > 1 && _group is null);

        var named = selection?.Group is { } g ? _groups.FirstOrDefault(x => x.Name.Equals(g, StringComparison.OrdinalIgnoreCase)) : null;
        if (named is not null && named.Packages.SequenceEqual(selection!.Packages, StringComparer.OrdinalIgnoreCase))
        {
            Group = named;
        }
        else if (selection is not null)
        {
            Selection.Replace(selection.Packages);
        }
    }

    public override string Title => "Deploy";

    /// <summary>The packages to deploy, in order.</summary>
    public PackageListEditor Selection { get; }

    public IReadOnlyList<GroupView> Groups => _groups;

    /// <summary>A saved group to start from. Changing the list afterwards makes it a one-off.</summary>
    public GroupView? Group
    {
        get => _group;
        set
        {
            if (Set(ref _group, value) && value is not null)
            {
                _settingGroup = true;
                Selection.Replace(value.Packages);
                Selection.ContinueAfterFailure = value.ContinueAfterFailure;
                _settingGroup = false;
                OnSelectionChanged();
            }
            OnPropertyChanged(nameof(GroupNote));
            OnPropertyChanged(nameof(IsGroup));
        }
    }

    public bool HasGroups => _groups.Count > 0;

    /// <summary>Deploying a saved group as it is.</summary>
    public bool IsGroup => _group is not null;

    public string GroupNote => _group is null
        ? string.Empty
        : $"Deploying the group '{_group.Name}'. Changing the list makes this a one-off deployment; the group stays as it is.";

    /// <summary>The single package, when there's just one (for convenience).</summary>
    public string? Package
    {
        get => Selection.Count == 1 ? Selection.Names[0] : null;
        set
        {
            Group = null;
            Selection.Replace(value is null ? [] : [value]);
        }
    }

    public string PackageInfo
    {
        get
        {
            var names = Selection.Names;
            if (names.Count == 0)
            {
                return "Add the package to deploy, or choose a group.";
            }
            var details = names.Select(n => _details.GetValueOrDefault(n)).ToList();
            if (details.Any(d => d is null))
            {
                return Selection.SummaryText;
            }
            if (names.Count == 1)
            {
                var d = details[0]!;
                return $"{(string.IsNullOrEmpty(d.Version) ? string.Empty : $"Version {d.Version}. ")}{Format.Count(d.Steps.Count, "step")}" +
                       (d.Conditions.Count > 0 ? ". Only runs where: " + string.Join("; ", d.Conditions) : ".");
            }
            return $"{Selection.SummaryText.TrimEnd('.')}: {Format.Count(details.Sum(d => d!.Steps.Count), "step")} in all.";
        }
    }

    /// <summary>Why the packages can't be deployed yet, if anything.</summary>
    public string ProblemsText
    {
        get
        {
            var problems = Selection.Names
                .Select(n => (Name: n, Detail: _details.GetValueOrDefault(n)))
                .Where(x => x.Detail is { Problems.Count: > 0 })
                .Select(x => (Selection.Count > 1 ? x.Name + ": " : string.Empty) + string.Join(" ", x.Detail!.Problems))
                .ToList();
            return problems.Count == 0 ? string.Empty
                : (Selection.Count > 1 ? "Some packages can't be deployed yet. " : "This package can't be deployed yet: ") + string.Join(" ", problems);
        }
    }

    public bool HasProblems => ProblemsText.Length > 0;

    /// <summary>Computer names, one per line (commas, semicolons and spaces also separate them).</summary>
    public string TargetsText
    {
        get => _targetsText;
        set
        {
            if (Set(ref _targetsText, value))
            {
                OnPropertyChanged(nameof(Computers));
                OnPropertyChanged(nameof(CountText));
            }
        }
    }

    public IReadOnlyList<string> Computers => ComputerNames.Parse(_targetsText);

    public string CountText => Computers.Count == 0 ? "No computers yet." : Format.Count(Computers.Count, "computer");

    public string ThrottleText
    {
        get => _throttleText;
        set => Set(ref _throttleText, value);
    }

    public string TimeoutText
    {
        get => _timeoutText;
        set => Set(ref _timeoutText, value);
    }

    public string RebootTimeoutText
    {
        get => _rebootTimeoutText;
        set => Set(ref _rebootTimeoutText, value);
    }

    public bool KeepFiles
    {
        get => _keepFiles;
        set => Set(ref _keepFiles, value);
    }

    public string RunAsText => _session.Status is { } s
        ? $"Runs on {s.Computer} as {s.Account}. Closing the console doesn't stop it."
        : string.Empty;

    public Command AddFromFileCommand { get; }

    public Command AddFromDirectoryCommand { get; }

    public Command ClearCommand { get; }

    public AsyncCommand DeployCommand { get; }

    public AsyncCommand SaveAsGroupCommand { get; }

    /// <summary>The new deployment's ID, once started.</summary>
    public string? StartedId { get; private set; }

    /// <summary>True if a group was saved from here (so the Packages screen should reload).</summary>
    public bool GroupsChanged { get; private set; }

    public void AddComputers(IEnumerable<string> names) =>
        TargetsText = string.Join(Environment.NewLine, ComputerNames.Parse([_targetsText, .. names]));

    private void OnSelectionChanged()
    {
        if (!_settingGroup && _group is not null &&
            !(_group.Packages.SequenceEqual(Selection.Names, StringComparer.OrdinalIgnoreCase) && _group.ContinueAfterFailure == Selection.ContinueAfterFailure))
        {
            _group = null;
            OnPropertyChanged(nameof(Group));
            OnPropertyChanged(nameof(GroupNote));
            OnPropertyChanged(nameof(IsGroup));
        }
        OnPropertyChanged(nameof(Package));
        RaiseInfo();
        _ = LoadDetailsAsync();
    }

    private void RaiseInfo()
    {
        OnPropertyChanged(nameof(PackageInfo));
        OnPropertyChanged(nameof(ProblemsText));
        OnPropertyChanged(nameof(HasProblems));
    }

    private async Task LoadDetailsAsync()
    {
        foreach (var name in Selection.Names.Where(n => !_details.ContainsKey(n)).ToList())
        {
            PackageDetail? detail = null;
            await _session.RunQuietlyAsync(async () => detail = await _session.Server.GetPackageAsync(name).ConfigureAwait(true)).ConfigureAwait(true);
            _details[name] = detail;
            RaiseInfo();
        }
    }

    private void AddFromFile()
    {
        var file = _session.Ui.PickFile("Choose a list of computers", "Text or CSV files (*.txt;*.csv)|*.txt;*.csv|All files (*.*)|*.*");
        if (file is null)
        {
            return;
        }
        try
        {
            var names = ComputerNames.FromFileLines(File.ReadLines(file)).ToList();
            if (names.Count == 0)
            {
                _session.Ui.ShowMessage($"No computer names found in {Path.GetFileName(file)}. Put one name per line, or a CSV with the names in the first column.",
                    Title, MessageKind.Warning);
                return;
            }
            AddComputers(names);
        }
        catch (IOException ex)
        {
            _session.Ui.ShowMessage(ex.Message, Title, MessageKind.Error);
        }
        catch (UnauthorizedAccessException ex)
        {
            _session.Ui.ShowMessage(ex.Message, Title, MessageKind.Error);
        }
    }

    private void AddFromDirectory()
    {
        var picker = new DirectoryPickerViewModel(_session);
        if (_session.Ui.ShowDialog(picker))
        {
            AddComputers(picker.Results);
        }
    }

    private async Task SaveAsGroupAsync()
    {
        var editor = new GroupEditorViewModel(_session, Selection.Available, null, Selection.Names, Selection.ContinueAfterFailure);
        if (_session.Ui.ShowDialog(editor) && editor.Saved is { } saved)
        {
            GroupsChanged = true;
            _groups = [.. _groups.Append(saved).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)];
            OnPropertyChanged(nameof(Groups));
            OnPropertyChanged(nameof(HasGroups));
            Group = saved;
        }
    }

    private async Task DeployAsync()
    {
        if (Selection.Count == 0)
        {
            return;
        }
        if (!TryNumber(_throttleText, "Computers at once", 1, 128, out var throttle) ||
            !TryNumber(_timeoutText, "Timeout per computer", 1, 24 * 60, out var timeout) ||
            !TryNumber(_rebootTimeoutText, "Wait for restarts", 1, 240, out var rebootTimeout))
        {
            return;
        }
        var computers = Computers;
        var what = _group?.Name ?? string.Join(" + ", Selection.Names);
        if (computers.Count >= 50 && !_session.Ui.Confirm($"Deploy {what} to {computers.Count} computers?", Title))
        {
            return;
        }
        var targets = new TargetQuery(computers);
        var request = _group is not null
            ? new DeploymentRequest(null, targets, throttle, timeout, rebootTimeout, _keepFiles, Group: _group.Name)
            : Selection.Count == 1
                ? new DeploymentRequest(Selection.Names[0], targets, throttle, timeout, rebootTimeout, _keepFiles)
                : new DeploymentRequest(null, targets, throttle, timeout, rebootTimeout, _keepFiles, Selection.Names, ContinueAfterFailure: Selection.ContinueAfterFailure);
        DeploymentStarted? started = null;
        if (await _session.RunAsync($"Starting the deployment of {what}", async () =>
                started = await _session.Server.StartDeploymentAsync(request).ConfigureAwait(true)).ConfigureAwait(true) && started is not null)
        {
            StartedId = started.Id;
            Close(true);
        }
    }

    /// <summary>Reads an optional whole number; shows a message if it isn't one in range.</summary>
    private bool TryNumber(string text, string label, int min, int max, out int? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }
        if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var n) && n >= min && n <= max)
        {
            value = n;
            return true;
        }
        _session.Ui.ShowMessage(string.Create(CultureInfo.CurrentCulture, $"'{label}' needs to be a whole number from {min} to {max}."), Title, MessageKind.Warning);
        return false;
    }
}
