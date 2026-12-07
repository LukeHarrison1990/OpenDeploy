using System.Collections.ObjectModel;
using OpenDeploy.Client;

namespace OpenDeploy.Presentation;

/// <summary>What to deploy: one package, several in order, or a saved group (whose packages are listed too).</summary>
public sealed record DeploySelection(IReadOnlyList<string> Packages, string? Group = null);

/// <summary>The Packages screen: groups and packages, a filter, and a preview of the selected one.</summary>
public sealed class PackagesViewModel : ObservableObject
{
    private readonly Session _session;
    private readonly Func<DeploySelection?, IReadOnlyList<string>?, Task> _deploy;
    private List<PackageListRow> _all = [];
    private List<PackageSummary> _packages = [];
    private List<GroupView> _groups = [];
    private string _filter = string.Empty;
    private PackageListRow? _selected;
    private PackageDetail? _detail;
    private int _previewVersion;

    public PackagesViewModel(Session session, Func<DeploySelection?, IReadOnlyList<string>?, Task> deploy)
    {
        _session = session;
        _deploy = deploy;
        DeployCommand = new AsyncCommand(() => _deploy(SelectionToDeploy(), null), () => (_selected is not null || SelectedRows.Count > 0) && _session.IsConnected);
        NewGroupCommand = new AsyncCommand(() => EditGroupAsync(null), () => _session.IsConnected && _packages.Count > 0);
        EditGroupCommand = new AsyncCommand(() => EditGroupAsync((_selected as GroupRow)?.Group), () => _selected is GroupRow && _session.IsConnected);
        DeleteGroupCommand = new AsyncCommand(DeleteGroupAsync, () => _selected is GroupRow && _session.IsConnected);
        NewPackageCommand = new AsyncCommand(() => NewPackageAsync(null), () => _session.IsConnected);
        NewFromInstallerCommand = new AsyncCommand(NewFromInstallerAsync, () => _session.IsConnected);
        ImportPdqCommand = new AsyncCommand(ImportPdqAsync, () => _session.IsConnected);
        ImportCommand = new AsyncCommand(ImportFileAsync, () => _session.IsConnected);
        ExportCommand = new Command(Export, () => _session.IsConnected && _all.Count > 0);
        EditCommand = new AsyncCommand(EditAsync, () => _selected is not null && _session.IsConnected);
        DuplicateCommand = new AsyncCommand(DuplicateAsync, () => _selected is PackageRow && _session.IsConnected);
        DeleteCommand = new AsyncCommand(DeleteAsync, () => (_selected is not null || SelectedRows.Count > 0) && _session.IsConnected);
    }

    /// <summary>
    /// Every row selected (Ctrl+click and Shift+click select several), in the list's order. With
    /// none flagged, the current row.
    /// </summary>
    public IReadOnlyList<PackageListRow> SelectedRows
    {
        get
        {
            var rows = Items.Where(r => r.IsSelected).ToList();
            return rows.Count > 0 ? rows : _selected is null ? [] : [_selected];
        }
    }

    public ObservableCollection<PackageListRow> Items { get; } = [];

    /// <summary>Every package's summary, for the other screens.</summary>
    public IReadOnlyList<PackageSummary> All => _packages;

    public IReadOnlyList<GroupView> Groups => _groups;

    public string Filter
    {
        get => _filter;
        set
        {
            if (Set(ref _filter, value))
            {
                ApplyFilter();
            }
        }
    }

    public PackageListRow? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                _ = LoadPreviewAsync();
            }
        }
    }

    public AsyncCommand DeployCommand { get; }

    public AsyncCommand NewGroupCommand { get; }

    public AsyncCommand EditGroupCommand { get; }

    public AsyncCommand DeleteGroupCommand { get; }

    public AsyncCommand NewPackageCommand { get; }

    /// <summary>Pick an .msi or .exe, and start a package from it.</summary>
    public AsyncCommand NewFromInstallerCommand { get; }

    /// <summary>Brings packages (and folders, as groups) across from PDQ Deploy.</summary>
    public AsyncCommand ImportPdqCommand { get; }

    /// <summary>Imports an OpenDeploy export (.odpack) or PDQ Deploy export (.xml).</summary>
    public AsyncCommand ImportCommand { get; }

    /// <summary>Saves packages and groups to an OpenDeploy export file.</summary>
    public Command ExportCommand { get; }

    /// <summary>Opens the selected package (or group) for editing.</summary>
    public AsyncCommand EditCommand { get; }

    public AsyncCommand DuplicateCommand { get; }

    /// <summary>Deletes the selected package (or group).</summary>
    public AsyncCommand DeleteCommand { get; }

    public string CountText
    {
        get
        {
            var total = Format.Count(_packages.Count, "package") + (_groups.Count > 0 ? ", " + Format.Count(_groups.Count, "group") : string.Empty);
            return _all.Count == Items.Count ? total : $"{Items.Count} shown of {total}";
        }
    }

    public bool HasPreview => _selected is not null && (_detail is not null || _selected is GroupRow);

    public string PreviewTitle => _selected switch
    {
        GroupRow g => $"{g.Name}: a group of {Format.Count(g.Group.Packages.Count, "package")}",
        PackageRow when _detail is { } d =>
            $"{d.Name}{(string.IsNullOrEmpty(d.Version) ? string.Empty : " " + d.Version)}: {Format.Count(d.Steps.Count, "step")}" +
            (d.Files.Count > 0 ? $", {Format.Count(d.Files.Count, "file")}" : string.Empty),
        _ => "Select a package or group to see what it does",
    };

    /// <summary>Heading for the right-hand side of the preview.</summary>
    public string SideTitle => _selected is GroupRow ? "If a package fails on a computer" : "Package conditions";

    public ObservableCollection<StepPreview> PreviewSteps { get; } = [];

    public ObservableCollection<string> PreviewConditions { get; } = [];

    public bool HasProblems => ProblemsText.Length > 0;

    public string ProblemsText => _selected switch
    {
        GroupRow { Group.Problems.Count: > 0 } g => "Can't be deployed yet: " + string.Join(" ", g.Group.Problems),
        PackageRow when _detail is { Problems.Count: > 0 } d => "Can't be deployed yet: " + string.Join(" ", d.Problems),
        _ => string.Empty,
    };

    /// <summary>Reloads the packages and groups, keeping the selection.</summary>
    public async Task LoadAsync()
    {
        var keep = _selected;
        _packages = [.. (await _session.Server.GetPackagesAsync().ConfigureAwait(true)).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)];
        _groups = [.. (await _session.Server.GetGroupsAsync().ConfigureAwait(true)).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)];
        _all = [.. _groups.Select(g => (PackageListRow)new GroupRow(g)), .. _packages.Select(p => new PackageRow(p))];
        ApplyFilter();
        var again = keep is null ? null : Items.FirstOrDefault(r => r.IsGroup == keep.IsGroup && r.Name.Equals(keep.Name, StringComparison.OrdinalIgnoreCase));
        if (again is not null)
        {
            _selected = again;
            OnPropertyChanged(nameof(Selected));
            await LoadPreviewAsync().ConfigureAwait(true);
        }
        else
        {
            Selected = null;
        }
        OnPropertyChanged(nameof(All));
        OnPropertyChanged(nameof(Groups));
    }

    /// <summary>Selects a row by name (e.g. a group just saved).</summary>
    public void Select(string name, bool group) =>
        Selected = Items.FirstOrDefault(r => r.IsGroup == group && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// What Deploy deploys: the selected package or group, or (with several selected) all of them in
    /// the list's order, groups giving their packages, as one deployment.
    /// </summary>
    private DeploySelection? SelectionToDeploy()
    {
        var rows = SelectedRows;
        if (rows.Count == 1)
        {
            return rows[0] switch
            {
                GroupRow g => new DeploySelection(g.Group.Packages, g.Name),
                PackageRow p => new DeploySelection([p.Name]),
                _ => null,
            };
        }
        var packages = rows.SelectMany(r => r is GroupRow g ? g.Group.Packages : [r.Name])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return packages.Count == 0 ? null : new DeploySelection(packages);
    }

    private Task NewFromInstallerAsync()
    {
        var file = _session.Ui.PickFile("Choose the installer", "Installers (*.msi;*.exe;*.msp;*.msu)|*.msi;*.exe;*.msp;*.msu|All files (*.*)|*.*");
        return file is null ? Task.CompletedTask : NewPackageAsync(file);
    }

    private Task NewPackageAsync(string? installer)
    {
        var editor = new PackageEditorViewModel(_session, [.. _packages.Select(p => p.Name)]);
        if (installer is not null)
        {
            editor.AddLocalFile(installer);
        }
        return OpenEditorAsync(editor);
    }

    private async Task EditAsync()
    {
        switch (_selected)
        {
            case GroupRow g:
                await EditGroupAsync(g.Group).ConfigureAwait(true);
                break;
            case PackageRow p:
                PackageSource? source = null;
                if (await _session.RunAsync($"Opening {p.Name}", async () => source = await _session.Server.GetPackageSourceAsync(p.Name).ConfigureAwait(true)).ConfigureAwait(true) &&
                    source is not null)
                {
                    await OpenEditorAsync(new PackageEditorViewModel(_session, [.. _packages.Select(x => x.Name)], source)).ConfigureAwait(true);
                }
                break;
        }
    }

    private Task ImportPdqAsync() => RunImportAsync(new PdqImportViewModel(_session));

    private async Task ImportFileAsync()
    {
        var file = _session.Ui.PickFile("Import packages",
            "OpenDeploy and PDQ Deploy exports (*.odpack;*.xml)|*.odpack;*.xml|OpenDeploy exports (*.odpack)|*.odpack|PDQ Deploy exports (*.xml)|*.xml");
        if (file is null)
        {
            return;
        }
        if (Path.GetExtension(file).Equals(".xml", StringComparison.OrdinalIgnoreCase))
        {
            var pdq = new PdqImportViewModel(_session);
            if (await pdq.LoadFilesAsync([file]).ConfigureAwait(true))
            {
                await RunImportAsync(pdq).ConfigureAwait(true);
            }
            return;
        }
        var archive = new ArchiveImportViewModel(_session);
        if (await archive.LoadFileAsync(file).ConfigureAwait(true))
        {
            await RunImportAsync(archive).ConfigureAwait(true);
        }
    }

    private void Export()
    {
        _session.Ui.ShowDialog(new ExportViewModel(_session, _packages, _groups, [.. SelectedRows.Select(r => r.Name)]));
    }

    private async Task RunImportAsync(ImportViewModel import)
    {
        _session.Ui.ShowDialog(import);
        if (import.Result is { } result)
        {
            await _session.RunAsync("Loading packages", LoadAsync).ConfigureAwait(true);
            if (result.Imported.Count > 0)
            {
                Select(result.Imported[0], group: false);
            }
        }
    }

    private async Task OpenEditorAsync(PackageEditorViewModel editor)
    {
        _session.Ui.ShowDialog(editor);
        // Reload even if it was closed without the final OK: an earlier save may have gone through.
        if (editor.SavedName is { } name)
        {
            await _session.RunAsync("Loading packages", LoadAsync).ConfigureAwait(true);
            Select(name, group: false);
        }
    }

    private async Task DuplicateAsync()
    {
        if (_selected is not PackageRow p)
        {
            return;
        }
        var name = $"{p.Name} (copy)";
        for (var n = 2; _packages.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); n++)
        {
            name = $"{p.Name} (copy {n})";
        }
        PackageSource? source = null;
        if (await _session.RunAsync($"Copying {p.Name}", async () =>
            {
                var copy = await _session.Server.CopyPackageAsync(p.Name, name).ConfigureAwait(true);
                source = await _session.Server.GetPackageSourceAsync(copy.Name).ConfigureAwait(true);
                await LoadAsync().ConfigureAwait(true);
            }).ConfigureAwait(true) && source is not null)
        {
            Select(source.Name, group: false);
            // Straight into the editor, so the copy can be renamed and changed.
            await OpenEditorAsync(new PackageEditorViewModel(_session, [.. _packages.Select(x => x.Name)], source)).ConfigureAwait(true);
        }
    }

    private async Task DeleteAsync()
    {
        if (SelectedRows.Count > 1)
        {
            await DeleteSeveralAsync(SelectedRows).ConfigureAwait(true);
            return;
        }
        if (_selected is GroupRow)
        {
            await DeleteGroupAsync().ConfigureAwait(true);
            return;
        }
        if (_selected is not PackageRow p)
        {
            return;
        }
        var inGroups = _groups.Where(g => g.Packages.Contains(p.Name, StringComparer.OrdinalIgnoreCase)).Select(g => g.Name).ToList();
        var text = $"Delete the package '{p.Name}' and its files?\n\nThis can't be undone. Its deployment history is kept." +
                   (inGroups.Count > 0 ? $"\n\nIt's in {(inGroups.Count == 1 ? "the group" : "these groups")}: {string.Join(", ", inGroups)}. Those will show it as missing until you edit them." : string.Empty);
        if (!_session.Ui.Confirm(text, "Delete package"))
        {
            return;
        }
        if (await _session.RunAsync($"Deleting {p.Name}", () => _session.Server.DeletePackageAsync(p.Name)).ConfigureAwait(true))
        {
            await _session.RunAsync("Loading packages", LoadAsync).ConfigureAwait(true);
        }
    }

    private async Task DeleteSeveralAsync(IReadOnlyList<PackageListRow> rows)
    {
        var packages = rows.OfType<PackageRow>().Select(r => r.Name).ToList();
        var groups = rows.OfType<GroupRow>().Select(r => r.Name).ToList();
        var what = string.Join(" and ", new[]
        {
            packages.Count > 0 ? Format.Count(packages.Count, "package") + " (and their files)" : null,
            groups.Count > 0 ? Format.Count(groups.Count, "group") : null,
        }.Where(t => t is not null));
        var names = string.Join(Environment.NewLine, rows.Take(15).Select(r => "  " + r.Name)) + (rows.Count > 15 ? $"{Environment.NewLine}  and {rows.Count - 15} more" : string.Empty);
        if (!_session.Ui.Confirm($"Delete {what}?{Environment.NewLine}{Environment.NewLine}{names}{Environment.NewLine}{Environment.NewLine}This can't be undone. Deployment history is kept.", "Delete"))
        {
            return;
        }
        await _session.RunAsync($"Deleting {what}", async () =>
        {
            foreach (var g in groups)
            {
                await _session.Server.DeleteGroupAsync(g).ConfigureAwait(true);
            }
            foreach (var p in packages)
            {
                await _session.Server.DeletePackageAsync(p).ConfigureAwait(true);
            }
        }).ConfigureAwait(true);
        await _session.RunAsync("Loading packages", LoadAsync).ConfigureAwait(true);
    }

    private async Task EditGroupAsync(GroupView? group)
    {
        // A new group starts with the selected packages, if any are selected.
        var chosen = SelectedRows.OfType<PackageRow>().Select(r => r.Name).ToArray();
        var start = group is null && chosen.Length > 0 ? chosen : null;
        var editor = new GroupEditorViewModel(_session, [.. _packages.Select(x => x.Name)], group, start);
        if (_session.Ui.ShowDialog(editor) && editor.Saved is { } saved)
        {
            await _session.RunAsync("Loading packages", LoadAsync).ConfigureAwait(true);
            Select(saved.Name, group: true);
        }
    }

    private async Task DeleteGroupAsync()
    {
        if (_selected is not GroupRow g ||
            !_session.Ui.Confirm($"Delete the group '{g.Name}'?\n\nIts packages aren't affected.", "Delete group"))
        {
            return;
        }
        if (await _session.RunAsync("Deleting the group", () => _session.Server.DeleteGroupAsync(g.Name)).ConfigureAwait(true))
        {
            await _session.RunAsync("Loading packages", LoadAsync).ConfigureAwait(true);
        }
    }

    private void ApplyFilter()
    {
        var words = _filter.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Items.Clear();
        foreach (var row in _all.Where(r => words.All(r.Matches)))
        {
            Items.Add(row);
        }
        OnPropertyChanged(nameof(CountText));
    }

    private async Task LoadPreviewAsync()
    {
        var version = ++_previewVersion;
        switch (_selected)
        {
            case null:
                ShowPreview(null);
                return;
            case GroupRow g:
                _detail = null;
                ShowGroup(g.Group);
                return;
            case PackageRow p:
                PackageDetail? detail = null;
                await _session.RunQuietlyAsync(async () => detail = await _session.Server.GetPackageAsync(p.Name).ConfigureAwait(true)).ConfigureAwait(true);
                if (version == _previewVersion)
                {
                    ShowPreview(detail);
                }
                return;
        }
    }

    private void ShowGroup(GroupView group)
    {
        PreviewSteps.Clear();
        PreviewConditions.Clear();
        for (var i = 0; i < group.Packages.Count; i++)
        {
            var name = group.Packages[i];
            var summary = _packages.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            var problems = group.Problems.Where(p => p.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase) || p.Contains($"'{name}'", StringComparison.OrdinalIgnoreCase)).ToList();
            var text = summary is null
                ? "Missing"
                : $"{(string.IsNullOrEmpty(summary.Version) ? string.Empty : summary.Version + ", ")}{Format.Count(summary.Steps, "step")}";
            PreviewSteps.Add(new StepPreview(new StepDetail(i + 1, name, "Package", summary is not null, text, []), problems.Count > 0 ? string.Join(" ", problems) : null));
        }
        PreviewConditions.Add(group.ContinueAfterFailure
            ? "The rest of that package is skipped, and the next package still runs."
            : "Nothing more runs on that computer.");
        if (!string.IsNullOrWhiteSpace(group.Description))
        {
            PreviewConditions.Add(group.Description);
        }
        RaisePreview();
    }

    private void ShowPreview(PackageDetail? detail)
    {
        _detail = detail;
        PreviewSteps.Clear();
        PreviewConditions.Clear();
        if (detail is not null)
        {
            foreach (var s in detail.Steps)
            {
                PreviewSteps.Add(new StepPreview(s));
            }
            foreach (var c in detail.Conditions)
            {
                PreviewConditions.Add(c);
            }
            if (PreviewConditions.Count == 0)
            {
                PreviewConditions.Add("None: runs on every computer");
            }
        }
        RaisePreview();
    }

    private void RaisePreview()
    {
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(PreviewTitle));
        OnPropertyChanged(nameof(SideTitle));
        OnPropertyChanged(nameof(ProblemsText));
        OnPropertyChanged(nameof(HasProblems));
        OnPropertyChanged(nameof(HasPreview));
    }

    public PackageDetail? Detail => _detail;
}

/// <summary>A row on the Packages screen: a package or a group.</summary>
public abstract class PackageListRow : ISelectable
{
    public bool IsSelected { get; set; }

    public abstract string Name { get; }

    public abstract bool IsGroup { get; }

    /// <summary>Segoe MDL2 Assets glyph: a box for a package, stacked boxes for a group.</summary>
    public string Icon => IsGroup ? "" : "";

    public abstract string Version { get; }

    /// <summary>Steps for a package; the number of packages for a group.</summary>
    public abstract string StepsText { get; }

    public abstract string Source { get; }

    public abstract string Updated { get; }

    public abstract string Description { get; }

    internal virtual bool Matches(string word) =>
        Name.Contains(word, StringComparison.OrdinalIgnoreCase) ||
        Source.Contains(word, StringComparison.OrdinalIgnoreCase) ||
        Description.Contains(word, StringComparison.OrdinalIgnoreCase);
}

public sealed class PackageRow(PackageSummary summary) : PackageListRow
{
    public PackageSummary Summary { get; } = summary;

    public override string Name => Summary.Name;

    public override bool IsGroup => false;

    public override string Version => Summary.Version ?? string.Empty;

    public override string StepsText => Summary.Steps.ToString(System.Globalization.CultureInfo.CurrentCulture);

    public override string Source => string.IsNullOrEmpty(Summary.WinGetId) ? "Your package" : $"Library ({Summary.WinGetId})";

    public override string Updated => Summary.Updated ?? string.Empty;

    public override string Description => Summary.Description ?? string.Empty;

    internal override bool Matches(string word) =>
        base.Matches(word) || (Summary.Source?.Contains(word, StringComparison.OrdinalIgnoreCase) ?? false);
}

public sealed class GroupRow(GroupView group) : PackageListRow
{
    public GroupView Group { get; } = group;

    public override string Name => Group.Name;

    public override bool IsGroup => true;

    public override string Version => string.Empty;

    public override string StepsText => Format.Count(Group.Packages.Count, "package");

    public override string Source => "Group";

    public override string Updated => string.Empty;

    public override string Description => Group.Description ?? string.Join(", ", Group.Packages);

    internal override bool Matches(string word) =>
        base.Matches(word) || Group.Packages.Any(p => p.Contains(word, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A step (or, for a group, a package) in the preview.</summary>
public sealed class StepPreview(StepDetail step, string? problem = null)
{
    public string Number => step.Number + ".";

    public string Name => string.IsNullOrEmpty(step.Name) ? step.Type : step.Name;

    public string Type => step.Type;

    public string Summary => step.Summary;

    public bool Enabled => step.Enabled;

    public string Notes =>
        problem ?? ((step.Enabled ? string.Empty : "Turned off. ") +
        (step.Conditions.Count > 0 ? "Only when: " + string.Join("; ", step.Conditions) : string.Empty));

    public bool HasNotes => Notes.Length > 0;
}
