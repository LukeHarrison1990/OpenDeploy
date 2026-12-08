using System.Collections.ObjectModel;
using OpenDeploy.Client;
using OpenDeploy.Core.Common;

namespace OpenDeploy.Presentation;

/// <summary>What to deploy: one package, several in order, or a folder (whose packages are listed too).</summary>
public sealed record DeploySelection(IReadOnlyList<string> Packages, string? Group = null);

/// <summary>Working out what's where in the folder tree, from the server's list of folders.</summary>
public static class FolderTree
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static IEnumerable<GroupView> Children(IReadOnlyList<GroupView> folders, string? parent) =>
        folders.Where(f => Names.Equals(f.Parent, parent)).OrderBy(f => f.Name, Names);

    /// <summary>Everything deploying a folder deploys, top to bottom: its folders first, then its own packages.</summary>
    public static List<string> PackagesIn(IReadOnlyList<GroupView> folders, string name)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var result = new List<string>();
        void Add(GroupView f, HashSet<string> seen)
        {
            if (!seen.Add(f.Name))
            {
                return;
            }
            foreach (var child in Children(folders, f.Name))
            {
                Add(child, seen);
            }
            result.AddRange(f.Packages.Where(p => !result.Contains(p, Names)));
        }
        if (folders.FirstOrDefault(f => Names.Equals(f.Name, name)) is { } folder)
        {
            Add(folder, new HashSet<string>(Names));
        }
        return result;
    }

    /// <summary>"Classroom › Science", for lists where nesting can't be shown.</summary>
    public static string PathOf(IReadOnlyList<GroupView> folders, string name)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var parts = new List<string>();
        var seen = new HashSet<string>(Names);
        for (var f = folders.FirstOrDefault(x => Names.Equals(x.Name, name)); f is not null && seen.Add(f.Name); f = f.Parent is null ? null : folders.FirstOrDefault(x => Names.Equals(x.Name, f.Parent)))
        {
            parts.Insert(0, f.Name);
        }
        return string.Join(" › ", parts);
    }

    /// <summary>Whether a folder is, or is inside, another.</summary>
    public static bool IsWithin(IReadOnlyList<GroupView> folders, string name, string ancestor)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var seen = new HashSet<string>(Names);
        for (var f = folders.FirstOrDefault(x => Names.Equals(x.Name, name)); f is not null && seen.Add(f.Name); f = f.Parent is null ? null : folders.FirstOrDefault(x => Names.Equals(x.Name, f.Parent)))
        {
            if (Names.Equals(f.Name, ancestor))
            {
                return true;
            }
        }
        return false;
    }

    public static string? FolderOf(IReadOnlyList<GroupView> folders, string package) =>
        folders.FirstOrDefault(f => f.Packages.Contains(package, Names))?.Name;
}

/// <summary>
/// The Packages screen: packages in folders, as a tree, like PDQ Deploy. Folders open and close;
/// packages and folders are moved by dragging them or with Move to folder; a filter, and a
/// preview of the selected package or folder.
/// </summary>
public sealed class PackagesViewModel : ObservableObject
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly Session _session;
    private readonly Func<DeploySelection?, IReadOnlyList<string>?, Task> _deploy;
    private readonly HashSet<string> _expanded = new(Names);
    private List<PackageSummary> _packages = [];
    private List<GroupView> _groups = [];
    private string _filter = string.Empty;
    private PackageListRow? _selected;
    private PackageDetail? _detail;
    private int _previewVersion;
    private bool _notesShown;

    public PackagesViewModel(Session session, Func<DeploySelection?, IReadOnlyList<string>?, Task> deploy)
    {
        _session = session;
        _deploy = deploy;
        DeployCommand = new AsyncCommand(() => _deploy(SelectionToDeploy(), null), () => (_selected is not null || SelectedRows.Count > 0) && _session.IsConnected);
        NewFolderCommand = new AsyncCommand(NewFolderAsync, () => _session.IsConnected);
        FolderSettingsCommand = new AsyncCommand(() => EditFolderAsync((_selected as FolderRow)?.Folder), () => _selected is FolderRow && _session.IsConnected);
        MoveToFolderCommand = new AsyncCommand(MoveToFolderAsync, () => SelectedRows.Count > 0 && _session.IsConnected);
        MoveUpCommand = new AsyncCommand(() => ReorderAsync(-1), () => CanReorder(-1));
        MoveDownCommand = new AsyncCommand(() => ReorderAsync(1), () => CanReorder(1));
        NewPackageCommand = new AsyncCommand(() => NewPackageAsync(null), () => _session.IsConnected);
        NewFromInstallerCommand = new AsyncCommand(NewFromInstallerAsync, () => _session.IsConnected);
        ImportPdqCommand = new AsyncCommand(ImportPdqAsync, () => _session.IsConnected);
        ImportCommand = new AsyncCommand(ImportFileAsync, () => _session.IsConnected);
        ExportCommand = new Command(Export, () => _session.IsConnected && (_packages.Count > 0 || _groups.Count > 0));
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

    /// <summary>The rows showing: folders, and the packages in the open ones, indented.</summary>
    public ObservableCollection<PackageListRow> Items { get; } = [];

    /// <summary>Every package's summary, for the other screens.</summary>
    public IReadOnlyList<PackageSummary> All => _packages;

    /// <summary>Every folder (the API calls them groups).</summary>
    public IReadOnlyList<GroupView> Groups => _groups;

    public string Filter
    {
        get => _filter;
        set
        {
            if (Set(ref _filter, value))
            {
                Rebuild();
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
                CommandRequery.Raise();
            }
        }
    }

    public AsyncCommand DeployCommand { get; }

    /// <summary>A new folder, inside the selected one (or beside the selected package), holding the selected packages.</summary>
    public AsyncCommand NewFolderCommand { get; }

    /// <summary>Rename a folder, describe it, order its packages, and choose what happens when one fails.</summary>
    public AsyncCommand FolderSettingsCommand { get; }

    public AsyncCommand MoveToFolderCommand { get; }

    /// <summary>Moves the selected package up within its folder (Ctrl+Up).</summary>
    public AsyncCommand MoveUpCommand { get; }

    /// <summary>Moves the selected package down within its folder (Ctrl+Down).</summary>
    public AsyncCommand MoveDownCommand { get; }

    public AsyncCommand NewPackageCommand { get; }

    /// <summary>Pick an .msi or .exe, and start a package from it.</summary>
    public AsyncCommand NewFromInstallerCommand { get; }

    /// <summary>Brings packages (and their folders) across from PDQ Deploy.</summary>
    public AsyncCommand ImportPdqCommand { get; }

    /// <summary>Imports an OpenDeploy export (.odpack) or PDQ Deploy export (.xml).</summary>
    public AsyncCommand ImportCommand { get; }

    /// <summary>Saves packages and folders to an OpenDeploy export file.</summary>
    public Command ExportCommand { get; }

    /// <summary>Opens the selected package for editing, or the selected folder's settings.</summary>
    public AsyncCommand EditCommand { get; }

    public AsyncCommand DuplicateCommand { get; }

    /// <summary>Deletes the selected packages and folders (a folder's contents move up a level).</summary>
    public AsyncCommand DeleteCommand { get; }

    public string CountText
    {
        get
        {
            var total = Format.Count(_packages.Count, "package") + (_groups.Count > 0 ? ", " + Format.Count(_groups.Count, "folder") : string.Empty);
            var text = _filter.Trim().Length == 0 ? total : $"{Items.Count(r => r is PackageRow)} found of {total}";
            return SortColumn is null ? text : $"{text}, sorted by {SortColumn}";
        }
    }

    // ---- Sorting ----

    /// <summary>The column the list is sorted by (Name, Version, Steps, Source, Updated, Description), or null for folder order.</summary>
    public string? SortColumn { get; private set; }

    public bool SortDescending { get; private set; }

    /// <summary>
    /// Clicking a column heading: sorts by it, then the other way, then goes back to folder
    /// order (the order folders deploy in). Sorting happens within each folder; folders stay
    /// above packages. Deploying a folder always uses the folder's own order.
    /// </summary>
    public void Sort(string column)
    {
        ArgumentException.ThrowIfNullOrEmpty(column);
        if (!SortColumns.Contains(column))
        {
            return;
        }
        if (!string.Equals(SortColumn, column, StringComparison.Ordinal))
        {
            (SortColumn, SortDescending) = (column, false);
        }
        else if (!SortDescending)
        {
            SortDescending = true;
        }
        else
        {
            (SortColumn, SortDescending) = (null, false);
        }
        OnPropertyChanged(nameof(SortColumn));
        OnPropertyChanged(nameof(SortDescending));
        Rebuild();
    }

    private static readonly string[] SortColumns = ["Name", "Version", "Steps", "Source", "Updated", "Description"];

    /// <summary>Puts packages in the chosen order; empty values always go last.</summary>
    private IEnumerable<PackageSummary> Sorted(IEnumerable<PackageSummary> packages)
    {
        if (SortColumn is null)
        {
            return packages;
        }
        var key = SortColumn switch
        {
            "Version" => (Func<PackageSummary, string?>)(p => p.Version),
            "Source" => p => string.IsNullOrEmpty(p.WinGetId) ? "Your package" : $"Library ({p.WinGetId})",
            "Updated" => p => p.Updated,
            "Description" => p => p.Description,
            _ => p => p.Name,
        };
        IComparer<string?> compare = SortColumn == "Version" ? VersionComparer.Instance : StringComparer.CurrentCultureIgnoreCase;
        var direction = SortDescending ? -1 : 1;
        var list = packages.ToList();
        var order = Comparer<PackageSummary>.Create((a, b) =>
        {
            int c;
            if (SortColumn == "Steps")
            {
                c = a.Steps.CompareTo(b.Steps);
            }
            else
            {
                var (x, y) = (key(a), key(b));
                if (string.IsNullOrEmpty(x) || string.IsNullOrEmpty(y))
                {
                    c = string.IsNullOrEmpty(x) == string.IsNullOrEmpty(y) ? 0 : string.IsNullOrEmpty(x) ? 1 : -1;
                    return c != 0 ? c : Names.Compare(a.Name, b.Name);
                }
                c = compare.Compare(x, y);
            }
            return c != 0 ? c * direction : Names.Compare(a.Name, b.Name);
        });
        list.Sort(order);
        return list;
    }

    /// <summary>Folders by name, the other way round when sorted by name the other way.</summary>
    private IEnumerable<GroupView> SortedFolders(IEnumerable<GroupView> folders) =>
        SortColumn == "Name" && SortDescending ? folders.OrderByDescending(f => f.Name, Names) : folders;

    public bool HasPreview => _selected is not null && (_detail is not null || _selected is FolderRow);

    public string PreviewTitle => _selected switch
    {
        FolderRow f => $"{f.Name}: a folder of {Format.Count(FolderTree.PackagesIn(_groups, f.Name).Count, "package")}",
        PackageRow when _detail is { } d =>
            $"{d.Name}{(string.IsNullOrEmpty(d.Version) ? string.Empty : " " + d.Version)}: {Format.Count(d.Steps.Count, "step")}" +
            (d.Files.Count > 0 ? $", {Format.Count(d.Files.Count, "file")}" : string.Empty),
        _ => "Select a package or folder to see what it does",
    };

    /// <summary>Heading for the right-hand side of the preview.</summary>
    public string SideTitle => _selected is FolderRow ? "If a package fails on a computer" : "Package conditions";

    public ObservableCollection<StepPreview> PreviewSteps { get; } = [];

    public ObservableCollection<string> PreviewConditions { get; } = [];

    public bool HasProblems => ProblemsText.Length > 0;

    public string ProblemsText => _selected switch
    {
        FolderRow f when FolderProblems(f.Name) is { Count: > 0 } problems => "Can't be deployed yet: " + string.Join(" ", problems),
        PackageRow when _detail is { Problems.Count: > 0 } d => "Can't be deployed yet: " + string.Join(" ", d.Problems),
        _ => string.Empty,
    };

    private List<string> FolderProblems(string name)
    {
        var inside = new HashSet<string>(Names);
        foreach (var f in _groups.Where(g => FolderTree.IsWithin(_groups, g.Name, name)))
        {
            inside.Add(f.Name);
        }
        return [.. _groups.Where(g => inside.Contains(g.Name)).SelectMany(g => g.Problems)];
    }

    /// <summary>Reloads the packages and folders, keeping the selection and which folders are open.</summary>
    public async Task LoadAsync()
    {
        (bool, string)? keep = _selected is null ? null : (_selected.IsGroup, _selected.Name);
        _packages = [.. (await _session.Server.GetPackagesAsync().ConfigureAwait(true)).OrderBy(p => p.Name, Names)];
        _groups = [.. (await _session.Server.GetGroupsAsync().ConfigureAwait(true)).OrderBy(g => g.Name, Names)];
        _expanded.RemoveWhere(name => !_groups.Any(g => Names.Equals(g.Name, name)));
        Rebuild(keep);
        OnPropertyChanged(nameof(All));
        OnPropertyChanged(nameof(Groups));
        if (!_notesShown)
        {
            _notesShown = true;
            await ShowFolderNotesAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Folders replaced groups: says once which packages were in more than one group, and where each went.</summary>
    private async Task ShowFolderNotesAsync()
    {
        List<string>? notes = null;
        await _session.RunQuietlyAsync(async () => notes = await _session.Server.GetFolderNotesAsync().ConfigureAwait(true)).ConfigureAwait(true);
        if (notes is not { Count: > 0 })
        {
            return;
        }
        _session.Ui.ShowMessage(
            "Package groups are now folders, and a package lives in one folder. These packages were in more than one group, " +
            "so each was kept in the first and taken out of the others:\n\n" + string.Join("\n", notes.Take(20).Select(n => "  " + n)) +
            (notes.Count > 20 ? $"\n  and {notes.Count - 20} more (see the server's log)" : string.Empty) +
            "\n\nTo deploy a set of packages from different folders, select them all and choose Deploy.",
            "Groups are now folders");
        await _session.RunQuietlyAsync(() => _session.Server.ClearFolderNotesAsync()).ConfigureAwait(true);
    }

    /// <summary>Selects a package or folder by name, opening the folders it's in.</summary>
    public void Select(string name, bool group)
    {
        var folder = group ? _groups.FirstOrDefault(g => Names.Equals(g.Name, name))?.Parent : FolderTree.FolderOf(_groups, name);
        var seen = new HashSet<string>(Names);
        for (var f = folder; f is not null && seen.Add(f); f = _groups.FirstOrDefault(g => Names.Equals(g.Name, f))?.Parent)
        {
            _expanded.Add(f);
        }
        Rebuild();
        Selected = Items.FirstOrDefault(r => r.IsGroup == group && Names.Equals(r.Name, name));
    }

    /// <summary>Opens or closes a folder.</summary>
    public void Toggle(string folder) => SetExpanded(folder, !_expanded.Contains(folder));

    public void SetExpanded(string folder, bool open)
    {
        if (open ? _expanded.Add(folder) : _expanded.Remove(folder))
        {
            Rebuild();
        }
    }

    /// <summary>The list, as a tree: folders (by name), then the top level's own packages (by name).</summary>
    private void Rebuild((bool Group, string Name)? keep = null)
    {
        keep ??= _selected is null ? null : ((bool, string)?)(_selected.IsGroup, _selected.Name);
        var words = _filter.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var filtering = words.Length > 0;
        var byName = _packages.GroupBy(p => p.Name, Names).ToDictionary(g => g.Key, g => g.First(), Names);
        var placed = new HashSet<string>(_groups.SelectMany(g => g.Packages), Names);
        var rows = new List<PackageListRow>();

        bool Matches(PackageSummary p) => words.All(w => PackageRow.Matches(p, w));
        bool HasMatch(GroupView f, HashSet<string> seen) =>
            seen.Add(f.Name) &&
            (words.All(w => f.Name.Contains(w, StringComparison.OrdinalIgnoreCase)) ||
             f.Packages.Any(p => byName.TryGetValue(p, out var s) && Matches(s)) ||
             FolderTree.Children(_groups, f.Name).Any(c => HasMatch(c, seen)));

        void AddFolder(GroupView f, int depth, HashSet<string> seen)
        {
            if (!seen.Add(f.Name) || (filtering && !HasMatch(f, new HashSet<string>(Names))))
            {
                return;
            }
            var open = filtering || _expanded.Contains(f.Name);
            rows.Add(new FolderRow(f, depth, open, FolderTree.PackagesIn(_groups, f.Name).Count, Toggle));
            if (!open)
            {
                return;
            }
            foreach (var child in SortedFolders(FolderTree.Children(_groups, f.Name)))
            {
                AddFolder(child, depth + 1, seen);
            }
            var inFolder = f.Packages.Where(byName.ContainsKey).Select(n => byName[n])
                .Where(p => !filtering || Matches(p) || words.All(w => f.Name.Contains(w, StringComparison.OrdinalIgnoreCase)));
            foreach (var p in Sorted(inFolder))
            {
                rows.Add(new PackageRow(p, depth + 1, f.Name));
            }
        }

        var visited = new HashSet<string>(Names);
        foreach (var f in SortedFolders(FolderTree.Children(_groups, null)))
        {
            AddFolder(f, 0, visited);
        }
        rows.AddRange(Sorted(_packages.Where(p => !placed.Contains(p.Name) && (!filtering || Matches(p)))).Select(p => new PackageRow(p, 0, null)));

        Items.Clear();
        foreach (var row in rows)
        {
            Items.Add(row);
        }
        OnPropertyChanged(nameof(CountText));

        var again = keep is { } k ? Items.FirstOrDefault(r => r.IsGroup == k.Group && Names.Equals(r.Name, k.Name)) : null;
        if (!ReferenceEquals(again, _selected))
        {
            var same = again is not null && _selected is not null && again.IsGroup == _selected.IsGroup && Names.Equals(again.Name, _selected.Name);
            _selected = again;
            OnPropertyChanged(nameof(Selected));
            if (!same)
            {
                _ = LoadPreviewAsync();
            }
            else if (again is FolderRow f)
            {
                ShowFolder(f.Folder);
            }
        }
        CommandRequery.Raise();
    }

    /// <summary>
    /// What Deploy deploys: the selected package or folder (everything in it, top to bottom), or
    /// (with several selected) all of them in the list's order, as one deployment.
    /// </summary>
    private DeploySelection? SelectionToDeploy()
    {
        var rows = SelectedRows;
        if (rows.Count == 1)
        {
            return rows[0] switch
            {
                FolderRow f => new DeploySelection(FolderTree.PackagesIn(_groups, f.Name), f.Name),
                PackageRow p => new DeploySelection([p.Name]),
                _ => null,
            };
        }
        var packages = rows.SelectMany(r => r is FolderRow f ? FolderTree.PackagesIn(_groups, f.Name) : [r.Name])
            .Distinct(Names).ToList();
        return packages.Count == 0 ? null : new DeploySelection(packages);
    }

    // ---- Moving things between folders ----

    /// <summary>
    /// Whether the dragged rows can be dropped there: a folder can't go inside itself, and
    /// nothing is dropped onto itself.
    /// </summary>
    public bool CanDrop(IReadOnlyList<PackageListRow> dragged, PackageListRow? target)
    {
        ArgumentNullException.ThrowIfNull(dragged);
        if (dragged.Count == 0 || !_session.IsConnected || (target is not null && dragged.Contains(target)))
        {
            return false;
        }
        var into = DropFolder(target);
        return !dragged.OfType<FolderRow>().Any(f => into is not null && FolderTree.IsWithin(_groups, into, f.Name));
    }

    /// <summary>The folder a drop onto this row puts things in: the folder itself, or the package's folder.</summary>
    private static string? DropFolder(PackageListRow? target) => target switch
    {
        FolderRow f => f.Name,
        PackageRow p => p.Folder,
        _ => null,
    };

    /// <summary>
    /// Drops rows onto a folder (into it, at the end), onto a package (into its folder, just
    /// before it), or onto empty space (to the top level).
    /// </summary>
    public async Task DropAsync(IReadOnlyList<PackageListRow> dragged, PackageListRow? target)
    {
        if (!CanDrop(dragged, target))
        {
            return;
        }
        var into = DropFolder(target);
        // Dropping onto a package puts things above it, which only means something in folder order.
        var before = target is PackageRow p && into is not null && SortColumn is null ? p.Name : null;
        await MoveAsync(dragged, into, before).ConfigureAwait(true);
    }

    private async Task MoveAsync(IReadOnlyList<PackageListRow> rows, string? into, string? before)
    {
        var packages = rows.OfType<PackageRow>().Select(r => r.Name).ToList();
        var folders = rows.OfType<FolderRow>().Select(r => r.Name).ToList();
        var where = into is null ? "the top level" : into;
        if (await _session.RunAsync($"Moving to {where}", () => _session.Server.MoveToFolderAsync(new FolderMove(packages, folders, into, before))).ConfigureAwait(true))
        {
            if (into is not null)
            {
                _expanded.Add(into);
            }
            await _session.RunAsync("Loading packages", LoadAsync).ConfigureAwait(true);
        }
    }

    private async Task MoveToFolderAsync()
    {
        var rows = SelectedRows;
        var moving = rows.OfType<FolderRow>().Select(r => r.Name).ToList();
        var choices = _groups.Where(g => !moving.Any(m => FolderTree.IsWithin(_groups, g.Name, m)))
            .Select(g => FolderTree.PathOf(_groups, g.Name)).Order(Names).ToList();
        var picker = new MoveToFolderViewModel(rows.Count == 1 ? rows[0].Name : Format.Count(rows.Count, "item"), choices);
        if (_session.Ui.ShowDialog(picker))
        {
            var into = picker.Chosen is null ? null : picker.Chosen.Split(" › ")[^1];
            await MoveAsync(rows, into, null).ConfigureAwait(true);
        }
    }

    private bool CanReorder(int direction)
    {
        if (_selected is not PackageRow { Folder: { } folder } p || !_session.IsConnected || SortColumn is not null)
        {
            return false;
        }
        var list = _groups.FirstOrDefault(g => Names.Equals(g.Name, folder))?.Packages;
        var i = list?.ToList().FindIndex(x => Names.Equals(x, p.Name)) ?? -1;
        return i >= 0 && i + direction >= 0 && i + direction < list!.Count;
    }

    private async Task ReorderAsync(int direction)
    {
        if (!CanReorder(direction) || _selected is not PackageRow { Folder: { } folder } p)
        {
            return;
        }
        var list = _groups.First(g => Names.Equals(g.Name, folder)).Packages.ToList();
        var i = list.FindIndex(x => Names.Equals(x, p.Name));
        // Up: before the one above. Down: before the one two below (or at the end).
        var before = direction < 0 ? list[i - 1] : i + 2 < list.Count ? list[i + 2] : null;
        await MoveAsync([p], folder, before).ConfigureAwait(true);
    }

    private async Task NewFolderAsync()
    {
        // Inside the selected folder, or beside the selected package; holding the selected packages.
        var parent = _selected switch
        {
            FolderRow f => f.Name,
            PackageRow p => p.Folder,
            _ => null,
        };
        var chosen = SelectedRows.OfType<PackageRow>().Select(r => r.Name).ToArray();
        var editor = new GroupEditorViewModel(_session, [.. _packages.Select(x => x.Name)], null, chosen, parent: parent);
        if (_session.Ui.ShowDialog(editor) && editor.Saved is { } saved)
        {
            if (parent is not null)
            {
                _expanded.Add(parent);
            }
            _expanded.Add(saved.Name);
            await _session.RunAsync("Loading packages", LoadAsync).ConfigureAwait(true);
            Select(saved.Name, group: true);
        }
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
            case FolderRow f:
                await EditFolderAsync(f.Folder).ConfigureAwait(true);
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
        var rows = SelectedRows;
        if (rows.Count > 1)
        {
            await DeleteSeveralAsync(rows).ConfigureAwait(true);
            return;
        }
        switch (_selected)
        {
            case FolderRow f:
                await DeleteFolderAsync(f).ConfigureAwait(true);
                return;
            case PackageRow p:
                var text = $"Delete the package '{p.Name}' and its files?\n\nThis can't be undone. Its deployment history is kept.";
                if (!_session.Ui.Confirm(text, "Delete package"))
                {
                    return;
                }
                if (await _session.RunAsync($"Deleting {p.Name}", () => _session.Server.DeletePackageAsync(p.Name)).ConfigureAwait(true))
                {
                    await _session.RunAsync("Loading packages", LoadAsync).ConfigureAwait(true);
                }
                return;
        }
    }

    /// <summary>Where a deleted folder's contents go.</summary>
    private static string UpALevel(GroupView folder) => folder.Parent is null ? "the top level" : $"'{folder.Parent}'";

    private async Task DeleteFolderAsync(FolderRow f)
    {
        var packages = f.Folder.Packages.Count;
        var folders = FolderTree.Children(_groups, f.Name).Count();
        var contents = packages + folders == 0
            ? "It's empty."
            : $"Its {string.Join(" and ", new[] { packages > 0 ? Format.Count(packages, "package") : null, folders > 0 ? Format.Count(folders, "folder") : null }.OfType<string>())} " +
              $"will move up to {UpALevel(f.Folder)}. No packages are deleted.";
        if (!_session.Ui.Confirm($"Delete the folder '{f.Name}'?\n\n{contents}", "Delete folder"))
        {
            return;
        }
        if (await _session.RunAsync("Deleting the folder", () => _session.Server.DeleteGroupAsync(f.Name)).ConfigureAwait(true))
        {
            await _session.RunAsync("Loading packages", LoadAsync).ConfigureAwait(true);
        }
    }

    private async Task DeleteSeveralAsync(IReadOnlyList<PackageListRow> rows)
    {
        var packages = rows.OfType<PackageRow>().Select(r => r.Name).ToList();
        var folders = rows.OfType<FolderRow>().Select(r => r.Name).ToList();
        var what = string.Join(" and ", new[]
        {
            packages.Count > 0 ? Format.Count(packages.Count, "package") + " (and their files)" : null,
            folders.Count > 0 ? Format.Count(folders.Count, "folder") : null,
        }.Where(t => t is not null));
        var names = string.Join(Environment.NewLine, rows.Take(15).Select(r => "  " + r.Name)) + (rows.Count > 15 ? $"{Environment.NewLine}  and {rows.Count - 15} more" : string.Empty);
        var folderNote = folders.Count > 0 ? $"{Environment.NewLine}{Environment.NewLine}What's in the folders moves up a level, unless it's being deleted too." : string.Empty;
        if (!_session.Ui.Confirm($"Delete {what}?{Environment.NewLine}{Environment.NewLine}{names}{folderNote}{Environment.NewLine}{Environment.NewLine}This can't be undone. Deployment history is kept.", "Delete"))
        {
            return;
        }
        await _session.RunAsync($"Deleting {what}", async () =>
        {
            foreach (var p in packages)
            {
                await _session.Server.DeletePackageAsync(p).ConfigureAwait(true);
            }
            foreach (var f in folders)
            {
                await _session.Server.DeleteGroupAsync(f).ConfigureAwait(true);
            }
        }).ConfigureAwait(true);
        await _session.RunAsync("Loading packages", LoadAsync).ConfigureAwait(true);
    }

    private async Task EditFolderAsync(GroupView? folder)
    {
        var editor = new GroupEditorViewModel(_session, [.. _packages.Select(x => x.Name)], folder);
        if (_session.Ui.ShowDialog(editor) && editor.Saved is { } saved)
        {
            if (folder is not null && _expanded.Remove(folder.Name))
            {
                _expanded.Add(saved.Name);
            }
            await _session.RunAsync("Loading packages", LoadAsync).ConfigureAwait(true);
            Select(saved.Name, group: true);
        }
    }

    private async Task LoadPreviewAsync()
    {
        var version = ++_previewVersion;
        switch (_selected)
        {
            case null:
                ShowPreview(null);
                return;
            case FolderRow f:
                _detail = null;
                ShowFolder(f.Folder);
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

    /// <summary>A folder's preview: everything deploying it deploys, in order.</summary>
    private void ShowFolder(GroupView folder)
    {
        PreviewSteps.Clear();
        PreviewConditions.Clear();
        var all = FolderTree.PackagesIn(_groups, folder.Name);
        var problems = FolderProblems(folder.Name);
        for (var i = 0; i < all.Count; i++)
        {
            var name = all[i];
            var summary = _packages.FirstOrDefault(p => Names.Equals(p.Name, name));
            var mine = problems.Where(p => p.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase) || p.Contains($"'{name}'", StringComparison.OrdinalIgnoreCase)).ToList();
            var inner = FolderTree.FolderOf(_groups, name);
            var text = summary is null
                ? "Missing"
                : $"{(string.IsNullOrEmpty(summary.Version) ? string.Empty : summary.Version + ", ")}{Format.Count(summary.Steps, "step")}" +
                  (inner is not null && !Names.Equals(inner, folder.Name) ? $", in {inner}" : string.Empty);
            PreviewSteps.Add(new StepPreview(new StepDetail(i + 1, name, "Package", summary is not null, text, []), mine.Count > 0 ? string.Join(" ", mine) : null));
        }
        PreviewConditions.Add(folder.ContinueAfterFailure
            ? "The rest of that package is skipped, and the next package still runs."
            : "Nothing more runs on that computer.");
        if (!string.IsNullOrWhiteSpace(folder.Description))
        {
            PreviewConditions.Add(folder.Description);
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

/// <summary>A row on the Packages screen: a folder or a package, indented by how deep it is.</summary>
public abstract class PackageListRow(int depth) : ObservableObject, ISelectable
{
    private bool _isDropTarget;
    private bool _isDropBefore;

    public bool IsSelected { get; set; }

    public abstract string Name { get; }

    public abstract bool IsGroup { get; }

    /// <summary>How many folders it's inside.</summary>
    public int Depth { get; } = depth;

    /// <summary>The space before the row's chevron, for its depth.</summary>
    public double Indent => Depth * 18;

    /// <summary>Segoe MDL2 Assets glyph: a box for a package; a folder, open or closed.</summary>
    public abstract string Icon { get; }

    /// <summary>A chevron, right when closed, down when open; nothing for a package.</summary>
    public virtual string Chevron => string.Empty;

    public abstract string Version { get; }

    /// <summary>Steps for a package; for a folder, how many packages deploying it deploys.</summary>
    public abstract string StepsText { get; }

    public abstract string Source { get; }

    public abstract string Updated { get; }

    public abstract string Description { get; }

    /// <summary>"3 packages" beside a folder's name; nothing for a package.</summary>
    public virtual string CountText => string.Empty;

    /// <summary>Opens or closes a folder; null for a package.</summary>
    public virtual Command? ToggleCommand => null;

    /// <summary>Something being dragged would go into this folder.</summary>
    public bool IsDropTarget
    {
        get => _isDropTarget;
        set => Set(ref _isDropTarget, value);
    }

    /// <summary>Something being dragged would go just above this package.</summary>
    public bool IsDropBefore
    {
        get => _isDropBefore;
        set => Set(ref _isDropBefore, value);
    }
}

public sealed class PackageRow(PackageSummary summary, int depth = 0, string? folder = null) : PackageListRow(depth)
{
    public PackageSummary Summary { get; } = summary;

    /// <summary>The folder it's in, or null at the top level.</summary>
    public string? Folder { get; } = folder;

    public override string Name => Summary.Name;

    public override bool IsGroup => false;

    public override string Icon => "\uE7B8";

    public override string Version => Summary.Version ?? string.Empty;

    public override string StepsText => Summary.Steps.ToString(System.Globalization.CultureInfo.CurrentCulture);

    public override string Source => string.IsNullOrEmpty(Summary.WinGetId) ? "Your package" : $"Library ({Summary.WinGetId})";

    public override string Updated => Summary.Updated ?? string.Empty;

    public override string Description => Summary.Description ?? string.Empty;

    internal static bool Matches(PackageSummary p, string word) =>
        p.Name.Contains(word, StringComparison.OrdinalIgnoreCase) ||
        (p.Description?.Contains(word, StringComparison.OrdinalIgnoreCase) ?? false) ||
        (p.WinGetId?.Contains(word, StringComparison.OrdinalIgnoreCase) ?? false) ||
        (p.Source?.Contains(word, StringComparison.OrdinalIgnoreCase) ?? false) ||
        (string.IsNullOrEmpty(p.WinGetId) ? "Your package" : "Library").Contains(word, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A folder, which opens to show what's in it.</summary>
public sealed class FolderRow : PackageListRow
{
    public FolderRow(GroupView folder, int depth, bool isExpanded, int packageCount, Action<string> toggle) : base(depth)
    {
        Folder = folder;
        IsExpanded = isExpanded;
        PackageCount = packageCount;
        _toggle = new Command(() => toggle(folder.Name));
    }

    private readonly Command _toggle;

    public GroupView Folder { get; }

    public bool IsExpanded { get; }

    /// <summary>Every package deploying it deploys, including those in folders inside it.</summary>
    public int PackageCount { get; }

    public override Command ToggleCommand => _toggle;

    public override string Name => Folder.Name;

    public override bool IsGroup => true;

    public override string Icon => IsExpanded ? "\uE838" : "\uE8B7";

    public override string Chevron => IsExpanded ? "\uE70D" : "\uE76C";

    public override string Version => string.Empty;

    public override string StepsText => string.Empty;

    public override string CountText => Format.Count(PackageCount, "package");

    public override string Source => string.Empty;

    public override string Updated => string.Empty;

    public override string Description => Folder.Description ?? string.Empty;
}

/// <summary>A step (or, for a folder, a package) in the preview.</summary>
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
