using System.Collections.ObjectModel;
using OpenDeploy.Client;

namespace OpenDeploy.Presentation;

/// <summary>
/// Add computers from Active Directory: browse the domain (or search it) on the left, and
/// add computers, OUs or groups to the list on the right. An OU or group adds every computer
/// in it (sub-OUs and nested groups included).
/// </summary>
public sealed class DirectoryPickerViewModel : DialogViewModel
{
    private readonly Session _session;
    private DirectoryNode? _current;
    private DirectoryNode? _selectedResult;
    private string _searchText = string.Empty;
    private string? _searchedFor;
    private bool _includeDisabled;
    private string _filter = string.Empty;
    private string _message = "Open the domain on the left, pick computers, OUs or groups (Ctrl+click or Shift+click for several), then click Add.";

    public DirectoryPickerViewModel(Session session)
    {
        _session = session;
        AddCommand = new AsyncCommand(() => AddAsync(ToAdd), () => ToAdd.Count > 0);
        SearchCommand = new AsyncCommand(SearchAsync, () => _searchText.Trim().Length >= 2);
        ClearSearchCommand = new Command(() => SearchText = string.Empty, () => IsSearching);
        AddFilterCommand = new AsyncCommand(AddFilterAsync, () => _filter.Trim().Length > 0);
        RemoveCommand = new Command(Remove, () => Chosen.Any(c => c.IsSelected));
        ClearCommand = new Command(() => { Chosen.Clear(); Sources.Clear(); Refresh(); }, () => Chosen.Count > 0);
        OkCommand = new Command(() => Close(true), () => Chosen.Count > 0);
        _ = LoadAsync();
    }

    public override string Title => "Add computers from Active Directory";

    public ObservableCollection<DirectoryNode> Roots { get; } = [];

    public ObservableCollection<DirectoryNode> SearchResults { get; } = [];

    public ObservableCollection<ChosenComputer> Chosen { get; } = [];

    /// <summary>The computer names chosen, for the Deploy dialog.</summary>
    public IReadOnlyList<string> Results => [.. Chosen.Select(c => c.Name)];

    /// <summary>
    /// The OUs, containers, groups and filters computers were added from (not single computers),
    /// so the inventory can keep adding new computers from the same places.
    /// </summary>
    public List<OpenDeploy.Protocol.DirectorySync> Sources { get; } = [];

    /// <summary>The item last clicked: the current search result, or the current tree item.</summary>
    public DirectoryNode? Current => IsSearching ? _selectedResult : _current;

    /// <summary>
    /// What Add adds: every item selected (Ctrl+click and Shift+click select several) in the
    /// search results or the tree, or the current one.
    /// </summary>
    public IReadOnlyList<DirectoryNode> ToAdd
    {
        get
        {
            var marked = (IsSearching ? SearchResults : AllNodes(Roots)).Where(n => n.IsMarked && !n.IsPlaceholder).ToList();
            return marked.Count > 0 ? marked : Current is { IsPlaceholder: false } current ? [current] : [];
        }
    }

    /// <summary>
    /// A click in the tree. A plain click selects just that item; Ctrl+click adds or removes one;
    /// Shift+click selects everything from the last item clicked to this one (adding to the
    /// selection with Ctrl too).
    /// </summary>
    public void Click(DirectoryNode node, bool control, bool shift)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.IsPlaceholder)
        {
            return;
        }
        if (shift)
        {
            var visible = VisibleNodes(Roots).ToList();
            var from = _anchor is null ? -1 : visible.IndexOf(_anchor);
            var to = visible.IndexOf(node);
            if (from < 0)
            {
                from = to;
            }
            if (!control)
            {
                Unmark();
            }
            for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++)
            {
                visible[i].IsMarked = true;
            }
        }
        else if (control)
        {
            node.IsMarked = !node.IsMarked;
            _anchor = node;
        }
        else
        {
            Unmark();
            node.IsMarked = true;
            _anchor = node;
        }
        _current = node;
        OnPropertyChanged(nameof(Current));
    }

    private DirectoryNode? _anchor;

    private void Unmark()
    {
        foreach (var n in AllNodes(Roots).Where(n => n.IsMarked))
        {
            n.IsMarked = false;
        }
    }

    /// <summary>Every item loaded so far, in tree order.</summary>
    private static IEnumerable<DirectoryNode> AllNodes(IEnumerable<DirectoryNode> nodes)
    {
        foreach (var n in nodes)
        {
            yield return n;
            foreach (var c in AllNodes(n.Children))
            {
                yield return c;
            }
        }
    }

    /// <summary>The items showing in the tree (inside open branches), top to bottom.</summary>
    private static IEnumerable<DirectoryNode> VisibleNodes(IEnumerable<DirectoryNode> nodes)
    {
        foreach (var n in nodes.Where(n => !n.IsPlaceholder))
        {
            yield return n;
            if (n.IsExpanded)
            {
                foreach (var c in VisibleNodes(n.Children))
                {
                    yield return c;
                }
            }
        }
    }

    public DirectoryNode? SelectedResult
    {
        get => _selectedResult;
        set
        {
            if (Set(ref _selectedResult, value))
            {
                OnPropertyChanged(nameof(Current));
            }
        }
    }

    /// <summary>Text to search the whole domain for (computers, groups and OUs).</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (Set(ref _searchText, value) && value.Trim().Length == 0)
            {
                _searchedFor = null;
                SearchResults.Clear();
                SelectedResult = null;
                OnPropertyChanged(nameof(IsSearching));
                OnPropertyChanged(nameof(Current));
            }
        }
    }

    /// <summary>Showing search results rather than the tree.</summary>
    public bool IsSearching => _searchedFor is not null;

    public bool IncludeDisabled
    {
        get => _includeDisabled;
        set => Set(ref _includeDisabled, value);
    }

    /// <summary>An LDAP filter for computers, e.g. (operatingSystem=*Windows 11*).</summary>
    public string Filter
    {
        get => _filter;
        set => Set(ref _filter, value);
    }

    /// <summary>A line about what just happened, under the lists.</summary>
    public string Message
    {
        get => _message;
        private set => Set(ref _message, value);
    }

    public string CountText => Chosen.Count == 0 ? "No computers chosen yet." : Format.Count(Chosen.Count, "computer");

    public AsyncCommand AddCommand { get; }

    public AsyncCommand SearchCommand { get; }

    public Command ClearSearchCommand { get; }

    public AsyncCommand AddFilterCommand { get; }

    public Command RemoveCommand { get; }

    public Command ClearCommand { get; }

    public Command OkCommand { get; }

    /// <summary>Waits for the first level of the tree (tests use this).</summary>
    public Task Loaded { get; private set; } = Task.CompletedTask;

    /// <summary>The tree's own selection moved (a click, or the arrow keys).</summary>
    internal void Selected(DirectoryNode node)
    {
        if (!node.IsMarked)
        {
            Unmark();
            node.IsMarked = true;
            _anchor = node;
        }
        _current = node;
        OnPropertyChanged(nameof(Current));
    }

    internal Task<List<DirectoryItemView>?> ChildrenAsync(string parent) => Fetch(() => _session.Server.GetDirectoryChildrenAsync(parent));

    private Task LoadAsync()
    {
        Loaded = LoadRootsAsync();
        return Loaded;
    }

    private async Task LoadRootsAsync()
    {
        var roots = await Fetch(() => _session.Server.GetDirectoryChildrenAsync(null)).ConfigureAwait(true);
        foreach (var r in roots ?? [])
        {
            var node = new DirectoryNode(this, r);
            Roots.Add(node);
            node.IsExpanded = true; // show the domain's top level straight away
            await node.Loading.ConfigureAwait(true);
        }
    }

    private async Task<T?> Fetch<T>(Func<Task<T>> call) where T : class
    {
        T? result = null;
        await _session.RunAsync("Reading Active Directory", async () => result = await call().ConfigureAwait(true)).ConfigureAwait(true);
        return result;
    }

    private async Task SearchAsync()
    {
        var text = _searchText.Trim();
        var found = await Fetch(() => _session.Server.SearchDirectoryAsync(text)).ConfigureAwait(true);
        if (found is null)
        {
            return;
        }
        _searchedFor = text;
        SearchResults.Clear();
        foreach (var f in found)
        {
            SearchResults.Add(new DirectoryNode(this, f));
        }
        SelectedResult = SearchResults.FirstOrDefault();
        if (SelectedResult is not null)
        {
            SelectedResult.IsMarked = true;
        }
        Message = found.Count == 0 ? $"Nothing in the domain is called anything like '{text}'."
            : found.Count >= 200 ? "Showing the first 200 matches. Type more to narrow it down."
            : $"{Format.Count(found.Count, "match")} for '{text}'.";
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(Current));
    }

    private async Task AddAsync(IReadOnlyList<DirectoryNode> nodes)
    {
        nodes = [.. nodes.Where(n => !n.IsPlaceholder)];
        if (nodes.Count == 0)
        {
            return;
        }
        if (nodes.FirstOrDefault(n => n.Item.Kind == "Domain") is { } domain &&
            !_session.Ui.Confirm($"Add every {(_includeDisabled ? string.Empty : "enabled ")}computer in {domain.Item.Name}?", Title))
        {
            return;
        }
        var names = await Fetch(() => _session.Server.GetDirectoryComputersAsync(
            new DirectoryComputersRequest([.. nodes.Select(n => new DirectoryRef(n.Item.DistinguishedName, n.Item.Kind))], _includeDisabled))).ConfigureAwait(true);
        if (names is null)
        {
            return;
        }
        var added = AddNames(names);
        foreach (var n in nodes.Where(n => n.Item.Kind != "Computer"))
        {
            var source = n.Item.Kind == "Group"
                ? new OpenDeploy.Protocol.DirectorySync { Group = n.Item.DistinguishedName, IncludeDisabled = _includeDisabled }
                : new OpenDeploy.Protocol.DirectorySync { SearchBase = n.Item.DistinguishedName, IncludeDisabled = _includeDisabled };
            if (!Sources.Any(x => x.Describe().Equals(source.Describe(), StringComparison.OrdinalIgnoreCase)))
            {
                Sources.Add(source);
            }
        }
        if (nodes.Count > 1)
        {
            Message = names.Count == 0 ? $"There are no {(_includeDisabled ? string.Empty : "enabled ")}computers in those {nodes.Count} items."
                : $"Added {Format.Count(added, "computer")} from {nodes.Count} items" + (added < names.Count ? $" ({names.Count - added} already in the list)." : ".");
            return;
        }
        var item = nodes[0].Item;
        Message = item.Kind == "Computer"
            ? added == 0 ? $"{item.Name} is already in the list." : $"Added {item.Name}."
            : names.Count == 0 ? $"There are no {(_includeDisabled ? string.Empty : "enabled ")}computers in {item.Name}."
            : $"Added {Format.Count(added, "computer")} from {item.Name}" + (added < names.Count ? $" ({names.Count - added} already in the list)." : ".");
    }

    private async Task AddFilterAsync()
    {
        var query = new TargetQuery(null, new DirectoryQueryDto(Filter: _filter.Trim(), IncludeDisabled: _includeDisabled));
        var names = await Fetch(() => _session.Server.ResolveTargetsAsync(query)).ConfigureAwait(true);
        if (names is not null)
        {
            var added = AddNames(names);
            Sources.Add(new OpenDeploy.Protocol.DirectorySync { Filter = _filter.Trim(), IncludeDisabled = _includeDisabled });
            Message = $"The filter matched {Format.Count(names.Count, "computer")}; {added} added.";
        }
    }

    /// <summary>Adds names not already chosen, keeping the list sorted. Returns how many were new.</summary>
    internal int AddNames(IEnumerable<string> names)
    {
        var all = new SortedSet<string>(Chosen.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        var before = all.Count;
        all.UnionWith(names);
        if (all.Count != before)
        {
            var selected = Chosen.Where(c => c.IsSelected).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Chosen.Clear();
            foreach (var n in all)
            {
                Chosen.Add(new ChosenComputer(n) { IsSelected = selected.Contains(n) });
            }
            Refresh();
        }
        return all.Count - before;
    }

    private void Remove()
    {
        foreach (var c in Chosen.Where(c => c.IsSelected).ToList())
        {
            Chosen.Remove(c);
        }
        Refresh();
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(Results));
    }
}

/// <summary>A domain, OU, container, group or computer in the tree or the search results.</summary>
public sealed class DirectoryNode : ObservableObject, ISelectable
{
    private bool _isMarked;

    /// <summary>Selected for adding (one of several, with Ctrl+click or Shift+click).</summary>
    public bool IsMarked
    {
        get => _isMarked;
        set => Set(ref _isMarked, value);
    }

    /// <summary>In the search results list, its selection is the same as being marked.</summary>
    bool ISelectable.IsSelected
    {
        get => IsMarked;
        set => IsMarked = value;
    }

    private readonly DirectoryPickerViewModel? _picker;
    private bool _isExpanded;
    private bool _isSelected;
    private bool _loaded;

    internal DirectoryNode(DirectoryPickerViewModel picker, DirectoryItemView item)
    {
        _picker = picker;
        Item = item;
        if (item.HasChildren)
        {
            Children.Add(new DirectoryNode()); // so the tree shows an expand arrow
        }
    }

    /// <summary>The "Loading…" stand-in child.</summary>
    private DirectoryNode()
    {
        Item = new DirectoryItemView("Loading…", string.Empty, string.Empty, null, false, false);
        IsPlaceholder = true;
    }

    public DirectoryItemView Item { get; }

    public bool IsPlaceholder { get; }

    public string Name => Item.Name;

    public string Kind => Item.Kind;

    /// <summary>Segoe MDL2 Assets glyph.</summary>
    public string Icon => Item.Kind switch
    {
        "Domain" => "",
        "OU" or "Container" => "",
        "Group" => "",
        "Computer" => "",
        _ => string.Empty,
    };

    /// <summary>For search results and tooltips: where it lives, e.g. "Computer in Workstations".</summary>
    public string Where
    {
        get
        {
            var parts = Item.DistinguishedName.Split(',', StringSplitOptions.TrimEntries);
            var parent = parts.Skip(1).FirstOrDefault(p => !p.StartsWith("DC=", StringComparison.OrdinalIgnoreCase));
            return parent is null ? Item.Kind : $"{Item.Kind} in {parent[(parent.IndexOf('=', StringComparison.Ordinal) + 1)..]}";
        }
    }

    public bool Disabled => Item.Disabled;

    public string Tooltip => IsPlaceholder ? string.Empty : Item.DistinguishedName + (Item.Disabled ? "\n(disabled)" : string.Empty);

    public ObservableCollection<DirectoryNode> Children { get; } = [];

    /// <summary>The children's load, once started.</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (Set(ref _isExpanded, value) && value && !_loaded && _picker is not null)
            {
                _loaded = true;
                Loading = LoadChildrenAsync();
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (Set(ref _isSelected, value) && value)
            {
                _picker?.Selected(this);
            }
        }
    }

    private async Task LoadChildrenAsync()
    {
        var children = await _picker!.ChildrenAsync(Item.DistinguishedName).ConfigureAwait(true);
        Children.Clear();
        foreach (var c in children ?? [])
        {
            Children.Add(new DirectoryNode(_picker, c));
        }
        if (children is null)
        {
            _loaded = false; // let them try again
        }
    }
}

/// <summary>A computer in the "to add" list.</summary>
public sealed class ChosenComputer(string name) : ObservableObject
{
    private bool _isSelected;

    public string Name { get; } = name;

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }
}
