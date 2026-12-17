using OpenDeploy.Client;
using OpenDeploy.Protocol;

namespace OpenDeploy.Presentation;

/// <summary>Chooses inventory collections, e.g. to deploy to the computers in them.</summary>
public sealed class CollectionPickerViewModel : DialogViewModel
{
    private readonly Session _session;
    private string _filter = string.Empty;

    public CollectionPickerViewModel(Session session, IReadOnlyList<CollectionView> collections)
    {
        ArgumentNullException.ThrowIfNull(collections);
        _session = session;
        var byId = collections.ToDictionary(c => c.Definition.Id, StringComparer.OrdinalIgnoreCase);
        string Path(CollectionDefinition d) =>
            d.Parent is { } p && byId.TryGetValue(p, out var parent) ? Path(parent.Definition) + " › " + d.Name : d.Name;
        All = [.. collections
            .Where(c => c.Definition.Kind != CollectionKinds.Folder && c.Problem is null)
            .Select(c => new CollectionChoiceItem(c.Definition.Id, Path(c.Definition), c.Count))
            .OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase)];
        OkCommand = new AsyncCommand(OkAsync, () => All.Any(c => c.IsChecked));
    }

    public override string Title => "Add computers from collections";

    public IReadOnlyList<CollectionChoiceItem> All { get; }

    public string Filter
    {
        get => _filter;
        set
        {
            if (Set(ref _filter, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(Items));
            }
        }
    }

    public IReadOnlyList<CollectionChoiceItem> Items => _filter.Length == 0
        ? All
        : [.. All.Where(c => c.Path.Contains(_filter, StringComparison.OrdinalIgnoreCase))];

    public AsyncCommand OkCommand { get; }

    /// <summary>The computers in the chosen collections (after OK).</summary>
    public IReadOnlyList<string> Results { get; private set; } = [];

    private async Task OkAsync()
    {
        var chosen = All.Where(c => c.IsChecked).ToList();
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (await _session.RunAsync("Finding the computers", async () =>
            {
                foreach (var c in chosen)
                {
                    names.UnionWith(await _session.Server.GetCollectionMembersAsync(c.Id).ConfigureAwait(true));
                }
            }).ConfigureAwait(true))
        {
            Results = [.. names];
            Close(true);
        }
    }
}

public sealed class CollectionChoiceItem(string id, string path, int count) : ObservableObject
{
    private bool _isChecked;

    public string Id { get; } = id;

    public string Path { get; } = path;

    public int Count { get; } = count;

    public string CountText => Format.Count(Count, "computer");

    public bool IsChecked
    {
        get => _isChecked;
        set => Set(ref _isChecked, value);
    }
}
