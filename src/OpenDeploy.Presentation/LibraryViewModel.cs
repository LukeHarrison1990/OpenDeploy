using System.Collections.ObjectModel;
using OpenDeploy.Client;

namespace OpenDeploy.Presentation;

/// <summary>
/// The Package Library screen: popular WinGet packages to import, importing by WinGet ID,
/// and keeping imported packages up to date.
/// </summary>
public sealed class LibraryViewModel : ObservableObject
{
    private readonly Session _session;
    private readonly Func<Task> _packagesChanged;
    private List<LibraryRow> _all = [];
    private string _search = string.Empty;
    private string _architecture = "x64";
    private string _preferType = "MSI";
    private bool _versionCheck = true;
    private string _importId = string.Empty;

    public LibraryViewModel(Session session, Func<Task> packagesChanged)
    {
        _session = session;
        _packagesChanged = packagesChanged;
        ImportCommand = new AsyncCommand(ImportAsync, () => _session.IsConnected && (_all.Any(r => r.IsChecked) || !string.IsNullOrWhiteSpace(_importId)));
        CheckUpdatesCommand = new AsyncCommand(CheckUpdatesAsync, () => _session.IsConnected);
        UpdateSelectedCommand = new AsyncCommand(() => UpdateAsync(Updates.Where(u => u.IsChecked)), () => Updates.Any(u => u.IsChecked));
        UpdateAllCommand = new AsyncCommand(() => UpdateAsync(Updates.Where(u => u.Status == UpdateRow.Available)),
            () => Updates.Any(u => u.Status == UpdateRow.Available));
    }

    public ObservableCollection<LibraryRow> Items { get; } = [];

    public ObservableCollection<UpdateRow> Updates { get; } = [];

    public IReadOnlyList<string> Architectures { get; } = ["x64", "x86", "arm64"];

    public IReadOnlyList<string> PreferTypes { get; } = ["MSI", "EXE"];

    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value))
            {
                ApplySearch();
            }
        }
    }

    public string Architecture
    {
        get => _architecture;
        set => Set(ref _architecture, value);
    }

    public string PreferType
    {
        get => _preferType;
        set => Set(ref _preferType, value);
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

    public string UpdatesText { get; private set; } = "Click 'Check for updates' to compare your library packages with WinGet.";

    public AsyncCommand ImportCommand { get; }

    public AsyncCommand CheckUpdatesCommand { get; }

    public AsyncCommand UpdateSelectedCommand { get; }

    public AsyncCommand UpdateAllCommand { get; }

    public async Task LoadAsync(IReadOnlyList<PackageSummary> packages)
    {
        if (_all.Count == 0)
        {
            var popular = await _session.Server.GetPopularAsync().ConfigureAwait(true);
            _all = [.. popular.Select(p => new LibraryRow(p, OnRowChecked))];
            ApplySearch();
        }
        MarkImported(packages);
    }

    public void MarkImported(IReadOnlyList<PackageSummary> packages)
    {
        var ids = packages.Where(p => !string.IsNullOrEmpty(p.WinGetId)).ToDictionary(p => p.WinGetId!, p => p.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var row in _all)
        {
            row.ImportedAs = ids.GetValueOrDefault(row.Id);
        }
    }

    private void OnRowChecked() => OnPropertyChanged(nameof(SelectedText));

    public string SelectedText
    {
        get
        {
            var n = _all.Count(r => r.IsChecked);
            return n == 0 ? "Tick the packages to import." : $"{Format.Count(n, "package")} ticked.";
        }
    }

    private void ApplySearch()
    {
        var words = _search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Items.Clear();
        foreach (var row in _all.Where(r => words.All(r.Matches)))
        {
            Items.Add(row);
        }
    }

    private async Task ImportAsync()
    {
        var ids = _all.Where(r => r.IsChecked).Select(r => r.Id).ToList();
        var typed = _importId.Trim();
        if (typed.Length > 0 && !ids.Contains(typed, StringComparer.OrdinalIgnoreCase))
        {
            ids.Add(typed);
        }
        var already = _all.Where(r => ids.Contains(r.Id, StringComparer.OrdinalIgnoreCase) && r.ImportedAs is not null).ToList();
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

        foreach (var row in _all)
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
public sealed class LibraryRow(PopularView view, Action checkedChanged) : ObservableObject
{
    private bool _isChecked;
    private string? _importedAs;

    public string Id => view.Id;

    public string Name => view.Name;

    public string Category => view.Category;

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
