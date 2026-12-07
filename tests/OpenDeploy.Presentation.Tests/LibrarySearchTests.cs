using OpenDeploy.Client;
using OpenDeploy.Presentation;

namespace OpenDeploy.Presentation.Tests;

/// <summary>Searching every package in WinGet from the Package Library screen.</summary>
public sealed class LibrarySearchTests
{
    private readonly FakeUi _ui = new();
    private readonly FakeServer _server = new();
    private readonly MainViewModel _main;
    private readonly LibraryViewModel _lib;

    public LibrarySearchTests()
    {
        _main = new MainViewModel(new Session(_server, _ui));
        _lib = _main.Library;
        _lib.SearchDelay = TimeSpan.Zero;
    }

    private async Task OpenAsync()
    {
        await _main.StartAsync();
        await _lib.LoadAsync(_main.Packages.All);
    }

    private static LibrarySearchResult Found(int total, params (string Id, string Name, string Version)[] items) =>
        new([.. items.Select(i => new LibraryItemView(i.Id, i.Name, i.Version, null))], total, 16733, null, null);

    [Fact]
    public async Task Shows_popular_packages_until_you_type()
    {
        await OpenAsync();
        Assert.Equal(3, _lib.Items.Count);
        Assert.Equal("Popular packages. Type to search every package in WinGet.", _lib.SearchStatus);
        Assert.Empty(_server.Searches);
    }

    [Fact]
    public async Task Adds_WinGets_matches_below_the_popular_ones()
    {
        await OpenAsync();
        _server.SearchResult = Found(3,
            ("Google.Chrome", "Google Chrome", "131.0"),
            ("Google.Chrome.Beta", "Google Chrome Beta", "132.0"),
            ("Hibbiki.Chromium", "Chromium", "131.0"));

        _lib.Search = "chrome";
        await _lib.SearchTask;

        Assert.Equal("chrome", Assert.Single(_server.Searches));
        Assert.Equal(new[] { "Google.Chrome", "Google.Chrome.Beta", "Hibbiki.Chromium" }, _lib.Items.Select(i => i.Id));
        // The popular row keeps its category and gains the version.
        var chrome = _lib.Items[0];
        Assert.Equal(("Browsers", "131.0"), (chrome.Category, chrome.Version));
        Assert.Equal("3 matches from 16,733 WinGet packages.", _lib.SearchStatus);
        Assert.False(_lib.IsSearching);
    }

    [Fact]
    public async Task Says_when_only_the_best_matches_are_listed()
    {
        await OpenAsync();
        _server.SearchResult = Found(450, ("Oracle.JavaRuntimeEnvironment", "Java 8", "8.0.431"));
        _lib.Search = "java";
        await _lib.SearchTask;
        Assert.Equal("The best 1 of 450 matches from 16,733 WinGet packages. Add words to narrow it down.", _lib.SearchStatus);
    }

    [Fact]
    public async Task Says_when_nothing_matches()
    {
        await OpenAsync();
        _lib.Search = "zzzz";
        await _lib.SearchTask;
        Assert.Empty(_lib.Items);
        Assert.Equal("Nothing in WinGet matches 'zzzz'.", _lib.SearchStatus);
    }

    [Fact]
    public async Task Explains_why_WinGet_couldnt_be_searched()
    {
        await OpenAsync();
        _server.SearchResult = new LibrarySearchResult([], 0, 0, null, "WinGet's package index couldn't be downloaded.");
        _lib.Search = "browsers";
        await _lib.SearchTask;
        Assert.Equal(2, _lib.Items.Count);    // the popular browsers are still there
        Assert.Equal("WinGet's package index couldn't be downloaded.", _lib.SearchStatus);
    }

    [Fact]
    public async Task Only_the_last_of_several_quick_searches_counts()
    {
        await OpenAsync();
        _lib.SearchDelay = TimeSpan.FromMilliseconds(50);
        _lib.Search = "c";
        _lib.Search = "ch";
        _lib.Search = "chr";
        await _lib.SearchTask;
        Assert.Equal("chr", Assert.Single(_server.Searches));
    }

    [Fact]
    public async Task Ticks_survive_a_new_search_and_all_get_imported()
    {
        await OpenAsync();
        _server.SearchResult = Found(1, ("PuTTY.PuTTY", "PuTTY", "0.82"));
        _lib.Search = "putty";
        await _lib.SearchTask;
        _lib.Items.Single().IsChecked = true;

        _server.SearchResult = Found(1, ("VideoLAN.VLC", "VLC media player", "3.0.21"));
        _lib.Search = "vlc";
        await _lib.SearchTask;
        _lib.Items.Single().IsChecked = true;
        Assert.Equal("2 packages ticked.", _lib.SelectedText);

        // Back to the first search: still ticked.
        _server.SearchResult = Found(1, ("PuTTY.PuTTY", "PuTTY", "0.82"));
        _lib.Search = "putty";
        await _lib.SearchTask;
        Assert.True(_lib.Items.Single().IsChecked);

        await _lib.ImportCommand.ExecuteAsync();
        Assert.Equal(new[] { "PuTTY.PuTTY", "VideoLAN.VLC" }, Assert.Single(_server.Imports).Ids.Order().ToArray());
        Assert.Equal("Tick the packages to import.", _lib.SelectedText);
    }

    [Fact]
    public async Task Marks_search_results_you_already_have()
    {
        await OpenAsync();
        _server.SearchResult = Found(1, ("7zip.7zip", "7-Zip", "24.09"), ("mcmilk.7zip-zstd", "7-Zip ZS", "24.09"));
        _lib.Search = "7zip";
        await _lib.SearchTask;
        Assert.Equal("Imported", _lib.Items.Single(i => i.Id == "7zip.7zip").ImportedText);
        Assert.Equal(string.Empty, _lib.Items.Single(i => i.Id == "mcmilk.7zip-zstd").ImportedText);
    }

    [Fact]
    public async Task Shows_the_selected_packages_details_and_installer()
    {
        await OpenAsync();
        _server.Details["Google.Chrome"] = new LibraryDetailsView("Google.Chrome", "Google Chrome", "131.0", "Google LLC", "A fast, secure browser.",
            "MSI for x64, installed silently for all users", null);

        _lib.Selected = _lib.Items.Single(i => i.Id == "Google.Chrome");
        await _lib.DetailsTask;

        Assert.True(_lib.HasDetails);
        Assert.Equal("Google Chrome 131.0", _lib.DetailsHeading);
        Assert.Equal("Google LLC (Google.Chrome)", _lib.DetailsPublisher);
        Assert.Equal("Installer: MSI for x64, installed silently for all users.", _lib.DetailsInstaller);
        Assert.True(_lib.CanDeploy);
        Assert.Equal(("Google.Chrome", "x64", "msi"), _server.DetailRequests[^1]);

        // Changing the architecture or installer preference looks again.
        _lib.Architecture = "arm64";
        await _lib.DetailsTask;
        Assert.Equal(("Google.Chrome", "arm64", "msi"), _server.DetailRequests[^1]);
    }

    [Fact]
    public async Task Says_why_a_package_cant_be_imported()
    {
        await OpenAsync();
        _server.Details["Mozilla.Firefox"] = new LibraryDetailsView("Mozilla.Firefox", "Firefox", "133.0", null, null, null,
            "No installer suitable for silent, machine-wide deployment on x64.");
        _lib.Selected = _lib.Items.Single(i => i.Id == "Mozilla.Firefox");
        await _lib.DetailsTask;
        Assert.False(_lib.CanDeploy);
        Assert.Equal("Mozilla.Firefox", _lib.DetailsPublisher);
        Assert.StartsWith("Can't be imported: No installer suitable", _lib.DetailsInstaller, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Explains_details_that_couldnt_be_read()
    {
        await OpenAsync();
        _lib.Selected = _lib.Items.Single(i => i.Id == "7zip.7zip");
        await _lib.DetailsTask;
        Assert.False(_lib.HasDetails);
        Assert.Equal("Couldn't read its manifest: WinGet package '7zip.7zip' wasn't found.", _lib.DetailsStatus);
    }
}
