using System.Collections.ObjectModel;
using OpenDeploy.Client;

namespace OpenDeploy.Presentation;

/// <summary>
/// The Package Library screen: search every package in WinGet (popular ones first), import them,
/// and keep imported packages up to date.
/// </summary>
public sealed class LibraryViewModel : ObservableObject
{
    private readonly Session _session;
    private readonly Func<Task> _packagesChanged;
    private readonly Dictionary<string, LibraryRow> _known = new(StringComparer.OrdinalIgnoreCase);
    private List<LibraryRow> _popular = [];
    private string _search = string.Empty;
    private string _architecture = "x64";
    private string _preferType = "MSI";
    private bool _versionCheck = true;
    private string _importId = string.Empty;
    private string _searchStatus = string.Empty;
    private bool _isSearching;
    private int _searchVersion;
    private LibraryRow? _selected;
    private LibraryDetailsView? _details;
    private const string ChooseHint = "Select a package to see what it is, and the installer importing it would use.";
    private string _detailsStatus = ChooseHint;
    private int _detailsVersion;

    public LibraryViewModel(Session session, Func<Task> packagesChanged)
    {
        _session = session;
        _packagesChanged = packagesChanged;
        ImportCommand = new AsyncCommand(ImportAsync, () => _session.IsConnected && (_known.Values.Any(r => r.IsChecked) || !string.IsNullOrWhiteSpace(_importId)));
        CheckUpdatesCommand = new AsyncCommand(CheckUpdatesAsync, () => _session.IsConnected);
        UpdateSelectedCommand = new AsyncCommand(() => UpdateAsync(Updates.Where(u => u.IsChecked)), () => Updates.Any(u => u.IsChecked));
        UpdateAllCommand = new AsyncCommand(() => UpdateAsync(Updates.Where(u => u.Status == UpdateRow.Available)),
            () => Updates.Any(u => u.Status == UpdateRow.Available));
    }

    public ObservableCollection<LibraryRow> Items { get; } = [];

    public ObservableCollection<UpdateRow> Updates { get; } = [];

    public IReadOnlyList<string> Architectures { get; } = ["x64", "x86", "arm64"];

    public IReadOnlyList<string> PreferTypes { get; } = ["MSI", "EXE"];

    /// <summary>How long to wait after typing stops before searching WinGet.</summary>
    public TimeSpan SearchDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>The latest search of WinGet (for tests to wait for).</summary>
    public Task SearchTask { get; private set; } = Task.CompletedTask;

    /// <summary>The latest details lookup (for tests to wait for).</summary>
    public Task DetailsTask { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Search text. Matching popular packages show straight away; once typing stops, every
    /// package in WinGet is searched and the rest of the matches added below them.
    /// </summary>
    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value))
            {
                ApplySearch();
                SearchTask = SearchWinGetAsync(++_searchVersion);
            }
        }
    }

    public string SearchStatus
    {
        get => _searchStatus;
        private set => Set(ref _searchStatus, value);
    }

    public bool IsSearching
    {
        get => _isSearching;
        private set => Set(ref _isSearching, value);
    }

    public string Architecture
    {
        get => _architecture;
        set
        {
            if (Set(ref _architecture, value))
            {
                LoadDetails();
            }
        }
    }

    public string PreferType
    {
        get => _preferType;
        set
        {
            if (Set(ref _preferType, value))
            {
                LoadDetails();
            }
        }
    }

    /// <summary>Adds a condition so computers that already have this version or newer are skipped.</summary>
    public bool VersionCheck
    {
        get => _versionCheck;
        set => Set(ref _versionCheck, value);
    }

    /// <summary>Any WinGet ID, for packages that aren't in the popular list.</summary>
    public string ImportId
    {
        get => _importId;
        set => Set(ref _importId, value);
    }

    /// <summary>The package selected in the list, whose details are shown beside it.</summary>
    public LibraryRow? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                LoadDetails();
            }
        }
    }

    public LibraryDetailsView? Details
    {
        get => _details;
        private set
        {
            if (Set(ref _details, value))
            {
                OnPropertyChanged(nameof(HasDetails));
                OnPropertyChanged(nameof(DetailsHeading));
                OnPropertyChanged(nameof(DetailsPublisher));
                OnPropertyChanged(nameof(DetailsInstaller));
                OnPropertyChanged(nameof(CanDeploy));
            }
        }
    }

    public bool HasDetails => _details is not null;

    public string DetailsHeading => _details is null ? string.Empty : $"{_details.Name} {_details.Version}";

    public string DetailsPublisher => _details is null ? string.Empty
        : string.IsNullOrWhiteSpace(_details.Publisher) ? _details.Id : $"{_details.Publisher} ({_details.Id})";

    /// <summary>The installer an import would use, or why the package can't be deployed.</summary>
    public string DetailsInstaller => _details is null ? string.Empty
        : _details.Problem is null ? $"Installer: {_details.Installer}." : $"Can't be imported: {_details.Problem}";

    public bool CanDeploy => _details is { Problem: null };

    /// <summary>"Reading the manifest…" or why the details couldn't be read; empty when they're shown.</summary>
    public string DetailsStatus
    {
        get => _detailsStatus;
        private set => Set(ref _detailsStatus, value);
    }

    public string UpdatesText { get; private set; } = "Click 'Check for updates' to compare your library packages with WinGet.";

    public AsyncCommand ImportCommand { get; }

    public AsyncCommand CheckUpdatesCommand { get; }

    public AsyncCommand UpdateSelectedCommand { get; }

    public AsyncCommand UpdateAllCommand { get; }

    public async Task LoadAsync(IReadOnlyList<PackageSummary> packages)
    {
        if (_popular.Count == 0)
        {
            var popular = await _session.Server.GetPopularAsync().ConfigureAwait(true);
            _popular = [.. popular.Select(p => Row(p.Id, p.Name, p.Category, null))];
            ApplySearch();
        }
        MarkImported(packages);
    }

    public void MarkImported(IReadOnlyList<PackageSummary> packages)
    {
        _imported = packages.Where(p => !string.IsNullOrEmpty(p.WinGetId)).GroupBy(p => p.WinGetId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);
        foreach (var row in _known.Values)
        {
            row.ImportedAs = _imported.GetValueOrDefault(row.Id);
        }
    }

    private Dictionary<string, string> _imported = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The row for a package: the same one each time, so ticks survive a new search.</summary>
    private LibraryRow Row(string id, string name, string? category, string? version)
    {
        if (!_known.TryGetValue(id, out var row))
        {
            row = new LibraryRow(id, name, category, version, OnRowChecked) { ImportedAs = _imported.GetValueOrDefault(id) };
            _known[id] = row;
        }
        else
        {
            row.Fill(category, version);
        }
        return row;
    }

    private void OnRowChecked()
    {
        OnPropertyChanged(nameof(SelectedText));
        CommandRequery.Raise();
    }

    public string SelectedText
    {
        get
        {
            var n = _known.Values.Count(r => r.IsChecked);
            return n == 0 ? "Tick the packages to import." : $"{Format.Count(n, "package")} ticked.";
        }
    }

    /// <summary>Popular packages matching the search, straight away.</summary>
    private void ApplySearch()
    {
        var words = _search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Show(_popular.Where(r => words.All(r.Matches)));
        SearchStatus = words.Length == 0
            ? "Popular packages. Type to search every package in WinGet."
            : "Searching WinGet…";
    }

    private void Show(IEnumerable<LibraryRow> rows)
    {
        var list = rows.ToList();
        if (list.SequenceEqual(Items))
        {
            return;
        }
        Items.Clear();
        foreach (var row in list)
        {
            Items.Add(row);
        }
    }

    private async Task SearchWinGetAsync(int version)
    {
        var text = _search.Trim();
        if (text.Length == 0 || !_session.IsConnected)
        {
            IsSearching = false;
            if (text.Length > 0)
            {
                SearchStatus = string.Empty;
            }
            return;
        }
        IsSearching = true;
        try
        {
            if (SearchDelay > TimeSpan.Zero)
            {
                await Task.Delay(SearchDelay).ConfigureAwait(true);
            }
            if (version != _searchVersion)
            {
                return;
            }
            var result = await _session.Server.SearchLibraryAsync(text).ConfigureAwait(true);
            if (version != _searchVersion)
            {
                return; // typing has moved on
            }
            // Popular matches stay first (and gain their latest version); the rest follow, best first.
            var popular = Items.ToList();
            var found = result.Items.Select(i => Row(i.Id, i.Name, i.Category, i.Version)).ToList();
            Show(popular.Concat(found.Except(popular)));
            SearchStatus = result.Problem is not null ? result.Problem
                : Items.Count == 0 ? $"Nothing in WinGet matches '{text}'."
                : result.Total > result.Items.Count
                    ? $"The best {result.Items.Count} of {result.Total:N0} matches from {result.Available:N0} WinGet packages. Add words to narrow it down."
                    : $"{(Items.Count == 1 ? "1 match" : $"{Items.Count} matches")} from {result.Available:N0} WinGet packages.";
        }
        catch (Exception ex) when (ex is ServerException or HttpRequestException or IOException or TaskCanceledException)
        {
            if (version == _searchVersion)
            {
                SearchStatus = $"Couldn't search WinGet: {ex.Message}";
            }
        }
        finally
        {
            if (version == _searchVersion)
            {
                IsSearching = false;
            }
        }
    }

    private void LoadDetails() => DetailsTask = LoadDetailsAsync(++_detailsVersion);

    private async Task LoadDetailsAsync(int version)
    {
        Details = null;
        if (_selected is not { } row || !_session.IsConnected)
        {
            DetailsStatus = ChooseHint;
            return;
        }
        DetailsStatus = $"Reading the {row.Name} manifest…";
        try
        {
            var details = await _session.Server.GetLibraryDetailsAsync(row.Id, _architecture, _preferType.ToLowerInvariant()).ConfigureAwait(true);
            if (version == _detailsVersion)
            {
                Details = details;
                DetailsStatus = string.Empty;
            }
        }
        catch (Exception ex) when (ex is ServerException or HttpRequestException or IOException or TaskCanceledException)
        {
            if (version == _detailsVersion)
            {
                DetailsStatus = $"Couldn't read its manifest: {ex.Message}";
            }
        }
    }

    private async Task ImportAsync()
    {
        var ids = _known.Values.Where(r => r.IsChecked).Select(r => r.Id).ToList();
        var typed = _importId.Trim();
        if (typed.Length > 0 && !ids.Contains(typed, StringComparer.OrdinalIgnoreCase))
        {
            ids.Add(typed);
        }
        var already = _known.Values.Where(r => ids.Contains(r.Id, StringComparer.OrdinalIgnoreCase) && r.ImportedAs is not null).ToList();
        if (already.Count > 0 &&
            !_session.Ui.Confirm(
                "Already in your packages:\n\n" + string.Join("\n", already.Select(r => r.Name)) +
                "\n\nImporting again replaces their installer and version check with the latest from WinGet (your own extra steps are kept). Carry on?",
                "Import packages"))
        {
            return;
        }

        List<ImportResult> results = [];
        var ok = await _session.RunAsync($"Importing {Format.Count(ids.Count, "package")} from WinGet", async () =>
            results = await _session.Server.ImportAsync(new ImportRequest(ids, _architecture, _preferType.ToLowerInvariant(), VersionCheck: _versionCheck))
                .ConfigureAwait(true)).ConfigureAwait(true);
        if (!ok)
        {
            return;
        }

        foreach (var row in _known.Values)
        {
            row.IsChecked = false;
        }
        ImportId = string.Empty;
        await _packagesChanged().ConfigureAwait(true);

        var good = results.Where(r => r.Ok).ToList();
        var bad = results.Where(r => !r.Ok).ToList();
        var message = (good.Count > 0 ? "Imported:\n" + string.Join("\n", good.Select(r => $"  {r.Package} {r.Version}")) + "\n\n" : string.Empty) +
            (bad.Count > 0 ? "Couldn't import:\n" + string.Join("\n", bad.Select(r => $"  {r.Id}: {r.Error}")) : string.Empty);
        _session.Ui.ShowMessage(message.Trim(), "Package Library", bad.Count > 0 ? MessageKind.Warning : MessageKind.Information);
    }

    private async Task CheckUpdatesAsync()
    {
        List<UpdateView> views = [];
        if (await _session.RunAsync("Checking WinGet for newer versions", async () =>
                views = await _session.Server.CheckUpdatesAsync().ConfigureAwait(true)).ConfigureAwait(true))
        {
            ShowUpdates(views);
        }
    }

    private async Task UpdateAsync(IEnumerable<UpdateRow> rows)
    {
        var names = rows.Select(r => r.Name).ToList();
        if (names.Count == 0)
        {
            return;
        }
        List<UpdateView> views = [];
        if (await _session.RunAsync($"Updating {Format.Count(names.Count, "package")}", async () =>
                views = await _session.Server.UpdateAsync(names).ConfigureAwait(true)).ConfigureAwait(true))
        {
            // Keep the rows that weren't updated this time.
            var done = views.Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            ShowUpdates([.. views, .. Updates.Where(u => !done.Contains(u.Name)).Select(u => u.View)]);
            await _packagesChanged().ConfigureAwait(true);
        }
    }

    private void ShowUpdates(List<UpdateView> views)
    {
        Updates.Clear();
        foreach (var v in views.OrderByDescending(v => v.UpdateAvailable && !v.Updated).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase))
        {
            Updates.Add(new UpdateRow(v, () => CommandRequery.Raise()));
        }
        var available = Updates.Count(u => u.Status == UpdateRow.Available);
        UpdatesText = views.Count == 0
            ? "None of your packages come from the library yet."
            : available == 0 ? "Everything is up to date." : $"{Format.Count(available, "update")} available.";
        OnPropertyChanged(nameof(UpdatesText));
    }
}

/// <summary>A package in the library list.</summary>
public sealed class LibraryRow(string id, string name, string? category, string? version, Action checkedChanged) : ObservableObject
{
    private bool _isChecked;
    private string? _importedAs;
    private string _category = category ?? string.Empty;
    private string _version = version ?? string.Empty;

    public string Id => id;

    public string Name => name;

    /// <summary>Its category in the popular list; empty for other WinGet packages.</summary>
    public string Category => _category;

    /// <summary>The latest version in WinGet, once a search has found it.</summary>
    public string Version => _version;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (Set(ref _isChecked, value))
            {
                checkedChanged();
            }
        }
    }

    /// <summary>The name of your package made from this one, if you've imported it.</summary>
    public string? ImportedAs
    {
        get => _importedAs;
        set
        {
            if (Set(ref _importedAs, value))
            {
                OnPropertyChanged(nameof(ImportedText));
            }
        }
    }

    public string ImportedText => _importedAs is null ? string.Empty : "Imported";

    /// <summary>Adds what a later search knows: the category (if it's popular) and latest version.</summary>
    internal void Fill(string? category, string? version)
    {
        if (!string.IsNullOrEmpty(category) && _category.Length == 0)
        {
            _category = category;
            OnPropertyChanged(nameof(Category));
        }
        if (!string.IsNullOrEmpty(version) && version != _version)
        {
            _version = version;
            OnPropertyChanged(nameof(Version));
        }
    }

    internal bool Matches(string word) =>
        Name.Contains(word, StringComparison.OrdinalIgnoreCase) ||
        Id.Contains(word, StringComparison.OrdinalIgnoreCase) ||
        Category.Contains(word, StringComparison.OrdinalIgnoreCase);
}

/// <summary>One of your library packages in the updates list.</summary>
public sealed class UpdateRow(UpdateView view, Action checkedChanged) : ObservableObject
{
    public const string Available = "Update available";
    private bool _isChecked;

    public UpdateView View { get; } = view;

    public string Name => View.Name;

    public string WinGetId => View.WinGetId;

    public string Current => View.Current ?? string.Empty;

    public string Latest => View.Latest;

    public string Status => View.Error is not null ? "Failed"
        : View.Updated ? "Updated"
        : View.UpdateAvailable ? Available
        : "Up to date";

    public string Detail => View.Error ?? string.Empty;

    public bool CanUpdate => View.UpdateAvailable && !View.Updated;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (Set(ref _isChecked, value && CanUpdate))
            {
                checkedChanged();
            }
        }
    }
}
