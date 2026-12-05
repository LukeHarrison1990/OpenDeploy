using System.Collections.ObjectModel;

namespace OpenDeploy.Presentation;

/// <summary>
/// An ordered list of packages, as used by the Deploy dialog and the group editor:
/// add, remove, move up and down, and what to do when one fails on a computer.
/// </summary>
public sealed class PackageListEditor : ObservableObject
{
    private string? _toAdd;
    private OrderedPackage? _selected;
    private bool _continueAfterFailure;

    public PackageListEditor(IReadOnlyList<string> available, IEnumerable<string>? packages = null, bool continueAfterFailure = true)
    {
        Available = available;
        _continueAfterFailure = continueAfterFailure;
        AddCommand = new Command(() => Add(_toAdd), () => _toAdd is not null && !Contains(_toAdd));
        foreach (var p in packages ?? [])
        {
            Add(p);
        }
        Items.CollectionChanged += (_, _) => Renumber();
    }

    /// <summary>Raised whenever the list or the failure setting changes.</summary>
    public event EventHandler? Changed;

    /// <summary>Every package that can be added.</summary>
    public IReadOnlyList<string> Available { get; }

    public ObservableCollection<OrderedPackage> Items { get; } = [];

    public IReadOnlyList<string> Names => [.. Items.Select(i => i.Name)];

    public int Count => Items.Count;

    /// <summary>The package picked in the "add" box.</summary>
    public string? ToAdd
    {
        get => _toAdd;
        set => Set(ref _toAdd, value);
    }

    public OrderedPackage? Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    public Command AddCommand { get; }

    /// <summary>When a package fails on a computer, carry on with the next one.</summary>
    public bool ContinueAfterFailure
    {
        get => _continueAfterFailure;
        set
        {
            if (Set(ref _continueAfterFailure, value))
            {
                OnPropertyChanged(nameof(StopOnFailure));
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>The other radio button.</summary>
    public bool StopOnFailure
    {
        get => !_continueAfterFailure;
        set => ContinueAfterFailure = !value;
    }

    /// <summary>Only matters with more than one package.</summary>
    public bool ShowFailureChoice => Items.Count > 1;

    public string SummaryText => Items.Count switch
    {
        0 => "Add the packages to deploy.",
        1 => "1 package.",
        _ => $"{Items.Count} packages, run in this order on each computer.",
    };

    public bool Contains(string name) => Items.Any(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public void Add(string? name)
    {
        var exact = name is null ? null : Available.FirstOrDefault(a => a.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
        if (exact is null || Contains(exact))
        {
            return;
        }
        var item = new OrderedPackage(this, exact);
        Items.Add(item);
        Selected = item;
        ToAdd = null;
    }

    /// <summary>Replaces the whole list.</summary>
    public void Replace(IEnumerable<string> names)
    {
        Items.Clear();
        foreach (var n in names)
        {
            Add(n);
        }
        Selected = null;
    }

    internal void Move(OrderedPackage item, int by)
    {
        var from = Items.IndexOf(item);
        var to = from + by;
        if (from >= 0 && to >= 0 && to < Items.Count)
        {
            Items.Move(from, to);
            Selected = item;
        }
    }

    internal void Remove(OrderedPackage item) => Items.Remove(item);

    internal bool IsFirst(OrderedPackage item) => Items.Count > 0 && Items[0] == item;

    internal bool IsLast(OrderedPackage item) => Items.Count > 0 && Items[^1] == item;

    private void Renumber()
    {
        foreach (var i in Items)
        {
            i.Refresh();
        }
        OnPropertyChanged(nameof(Names));
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(ShowFailureChoice));
        OnPropertyChanged(nameof(SummaryText));
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>One package in an ordered list, with its own up / down / remove buttons.</summary>
public sealed class OrderedPackage : ObservableObject
{
    private readonly PackageListEditor _list;

    internal OrderedPackage(PackageListEditor list, string name)
    {
        _list = list;
        Name = name;
        UpCommand = new Command(() => _list.Move(this, -1), () => !_list.IsFirst(this));
        DownCommand = new Command(() => _list.Move(this, 1), () => !_list.IsLast(this));
        RemoveCommand = new Command(() => _list.Remove(this));
    }

    public string Name { get; }

    public string Number => (_list.Items.IndexOf(this) + 1) + ".";

    public Command UpCommand { get; }

    public Command DownCommand { get; }

    public Command RemoveCommand { get; }

    internal void Refresh() => OnPropertyChanged(nameof(Number));
}
