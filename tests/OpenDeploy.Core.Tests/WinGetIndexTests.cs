using System.IO.Compression;
using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using OpenDeploy.Core.Common;
using OpenDeploy.Core.Library;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Core.Tests;

/// <summary>Searching WinGet's own index, and keeping a copy of it up to date.</summary>
public sealed class WinGetIndexTests : IDisposable
{
    private static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "winget-index", "index.db");
    private static readonly Lazy<WinGetIndex> Index = new(() => WinGetIndex.FromDatabase(Fixture));

    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    /// <summary>A source2.msix: a zip with the database at Public/index.db.</summary>
    private static byte[] Msix(string? database = null)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntry("AppxManifest.xml").Open().Dispose();
            zip.CreateEntryFromFile(database ?? Fixture, "Public/index.db");
        }
        return stream.ToArray();
    }

    // ---- Reading ----

    [Fact]
    public void Reads_every_package_with_its_tags()
    {
        var index = Index.Value;
        Assert.Equal(10, index.Entries.Count);
        var zip = index.Find("7zip.7zip")!;
        Assert.Equal("7-Zip", zip.Name);
        Assert.Equal("7zip", zip.Moniker);
        Assert.Equal("24.09", zip.Version);
        Assert.Equal(new[] { "archiver", "zip", "compression" }, zip.Tags);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796648304), index.Published);
    }

    [Fact]
    public void Finds_an_ID_whatever_its_case()
    {
        Assert.Equal("Google.Chrome", Index.Value.Find("google.CHROME")?.Id);
        Assert.Null(Index.Value.Find("Google.Chrom"));
    }

    [Fact]
    public void Refuses_a_database_in_another_format()
    {
        var other = _dir.Combine("other.db");
        // An empty file is a valid, empty SQLite database: no packages table.
        File.WriteAllBytes(other, []);
        Assert.Throws<InvalidDataException>(() => WinGetIndex.FromDatabase(other));
    }

    // ---- Searching ----

    private static List<string> Search(string text, int max = 20) => Index.Value.Search(text, max, out _).Select(e => e.Id).ToList();

    [Fact]
    public void Puts_the_exact_match_first()
    {
        Assert.Equal("Google.Chrome", Search("chrome")[0]);
        Assert.Equal("Google.Chrome", Search("Google.Chrome")[0]);
        Assert.Equal("Google.Chrome.Beta", Search("google.chrome.beta")[0]);
        Assert.Equal("7zip.7zip", Search("7zip")[0]);
        Assert.Equal("Notepad++.Notepad++", Search("notepad++")[0]);
    }

    [Fact]
    public void Finds_names_starting_with_or_containing_the_text()
    {
        var chrome = Search("chrom");
        Assert.Equal(new[] { "Google.Chrome", "Hibbiki.Chromium", "Google.Chrome.Beta", "eloston.ungoogled-chromium" }.Order(), chrome.Order());
        Assert.Equal("Hibbiki.Chromium", chrome[0]);   // its name starts with "chrom"
    }

    [Fact]
    public void Every_word_must_match()
    {
        Assert.Equal(new[] { "VideoLAN.VLC" }, Search("vlc player"));
        Assert.Equal(new[] { "Google.Chrome.Beta" }, Search("chrome beta"));
        Assert.Empty(Search("chrome player"));
    }

    [Fact]
    public void Matches_tags()
    {
        Assert.Equal(new[] { "7zip.7zip" }, Search("archiver"));
        Assert.Equal(5, Search("browser").Count);
    }

    [Fact]
    public void Popular_packages_come_before_others_that_match_as_well()
    {
        // Both match "browser" only by tag; Firefox and Chrome are popular.
        var browsers = Search("browser");
        Assert.True(browsers.IndexOf("Mozilla.Firefox") < browsers.IndexOf("Hibbiki.Chromium"));
        Assert.True(browsers.IndexOf("Google.Chrome") < browsers.IndexOf("Google.Chrome.Beta"));
    }

    [Fact]
    public void Lists_the_best_and_counts_them_all()
    {
        var found = Index.Value.Search("browser", 2, out var total);
        Assert.Equal(2, found.Count);
        Assert.Equal(5, total);
    }

    [Fact]
    public void Nothing_to_search_for_finds_nothing()
    {
        Assert.Empty(Index.Value.Search("   ", 10, out var total));
        Assert.Equal(0, total);
    }

    // ---- The downloaded package ----

    [Fact]
    public void Takes_the_database_out_of_the_msix()
    {
        using var msix = new MemoryStream(Msix());
        var path = _dir.Combine("index.db");
        WinGetIndex.ExtractDatabase(msix, path);
        Assert.Equal(10, WinGetIndex.FromDatabase(path).Entries.Count);
    }

    [Fact]
    public void Refuses_an_msix_without_a_database()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntry("AppxManifest.xml").Open().Dispose();
        }
        stream.Position = 0;
        Assert.Throws<InvalidDataException>(() => WinGetIndex.ExtractDatabase(stream, _dir.Combine("x.db")));
    }

    // ---- Keeping a copy ----

    private sealed class FakeCdn : HttpMessageHandler
    {
        public byte[]? Body { get; set; } = Msix();

        public HttpStatusCode? Fail { get; set; }

        public string ETag { get; set; } = "\"v1\"";

        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (Fail is { } status)
            {
                return Task.FromResult(new HttpResponseMessage(status));
            }
            if (request.Headers.IfNoneMatch.Any(t => t.Tag == ETag))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body!) };
            response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(ETag);
            return Task.FromResult(response);
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 20, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task Downloads_once_then_uses_its_copy_for_a_day()
    {
        using var cdn = new FakeCdn();
        using var http = new HttpClient(cdn);
        var clock = new Clock();
        using var store = new WinGetIndexStore(_dir.Combine("cache"), http, clock);

        Assert.Equal(10, (await store.GetAsync()).Entries.Count);
        Assert.Equal(WinGetIndexStore.DefaultSource, Assert.Single(cdn.Requests).RequestUri);
        Assert.True(File.Exists(_dir.Combine("cache", "winget-index.db")));
        Assert.False(File.Exists(_dir.Combine("cache", "winget-index.msix.download")));

        clock.Now += TimeSpan.FromHours(23);
        await store.GetAsync();
        Assert.Single(cdn.Requests);

        // A day on, it asks whether there's a new one: there isn't.
        clock.Now += TimeSpan.FromHours(2);
        await store.GetAsync();
        Assert.Equal(2, cdn.Requests.Count);
        Assert.Equal("\"v1\"", Assert.Single(cdn.Requests[1].Headers.IfNoneMatch).Tag);
        Assert.Equal(clock.Now, store.Checked);
    }

    [Fact]
    public async Task A_new_store_uses_the_copy_already_downloaded()
    {
        using var cdn = new FakeCdn();
        using var http = new HttpClient(cdn);
        var clock = new Clock();
        using (var first = new WinGetIndexStore(_dir.Combine("cache"), http, clock))
        {
            await first.GetAsync();
        }
        using var second = new WinGetIndexStore(_dir.Combine("cache"), http, clock);
        Assert.Equal(10, (await second.GetAsync()).Entries.Count);
        Assert.Single(cdn.Requests);
    }

    [Fact]
    public async Task Keeps_its_copy_when_a_refresh_fails_and_waits_before_trying_again()
    {
        using var cdn = new FakeCdn();
        using var http = new HttpClient(cdn);
        var clock = new Clock();
        using var store = new WinGetIndexStore(_dir.Combine("cache"), http, clock);
        await store.GetAsync();

        cdn.Fail = HttpStatusCode.ServiceUnavailable;
        clock.Now += TimeSpan.FromDays(2);
        Assert.Equal(10, (await store.GetAsync()).Entries.Count);
        Assert.Equal(2, cdn.Requests.Count);

        // Not again straight away...
        await store.GetAsync();
        Assert.Equal(2, cdn.Requests.Count);

        // ...but after an hour.
        clock.Now += TimeSpan.FromMinutes(61);
        cdn.Fail = null;
        await store.GetAsync();
        Assert.Equal(3, cdn.Requests.Count);
    }

    [Fact]
    public async Task Without_a_copy_a_failure_is_an_error()
    {
        using var cdn = new FakeCdn { Fail = HttpStatusCode.Forbidden };
        using var http = new HttpClient(cdn);
        using var store = new WinGetIndexStore(_dir.Combine("cache"), http, new Clock());
        await Assert.ThrowsAsync<HttpRequestException>(() => store.GetAsync());
        Assert.Null(await store.TryGetAsync());
    }

    [Fact]
    public async Task A_damaged_download_doesnt_replace_a_good_copy()
    {
        using var cdn = new FakeCdn();
        using var http = new HttpClient(cdn);
        var clock = new Clock();
        using var store = new WinGetIndexStore(_dir.Combine("cache"), http, clock);
        await store.GetAsync();

        cdn.Body = Encoding.ASCII.GetBytes("not a zip");
        cdn.ETag = "\"v2\"";
        await store.GetAsync(refresh: true);
        Assert.Equal(10, (await store.GetAsync()).Entries.Count);
        Assert.Equal(10, WinGetIndex.FromDatabase(_dir.Combine("cache", "winget-index.db")).Entries.Count);
    }

    // ---- The library uses it ----

    [Fact]
    public async Task Imports_use_the_index_for_the_version_and_the_IDs_spelling()
    {
        using var web = new FakeWinGet(_dir.Combine("winget"));
        web.AddPackage("Contoso.Tool", "1.9.0", "nullsoft", Encoding.UTF8.GetBytes("old"));
        web.AddPackage("Contoso.Tool", "1.10.0", "nullsoft", Encoding.UTF8.GetBytes("new"));
        web.AddDownload(WinGetIndexStore.DefaultSource.ToString(), Msix());
        using var http = new HttpClient(web);
        using var store = new WinGetIndexStore(_dir.Combine("cache"), http);
        var repo = new PackageRepository(_dir.Combine("Packages"));
        var library = new PackageLibrary(repo, new WinGetClient(http), null, store);

        var p = await library.ImportAsync("contoso.tool", new ImportOptions());

        Assert.Equal("Contoso.Tool", p.Definition.WinGetId);
        Assert.Equal("1.10.0", p.Definition.Version);
        Assert.DoesNotContain(web.Requests, u => u.Host == "api.github.com");

        // Checking for updates needs nothing from GitHub either.
        web.Requests.Clear();
        var check = await library.CheckAsync(repo.Get("Contoso Tool"));
        Assert.Equal("1.10.0", check.Latest);
        Assert.False(check.UpdateAvailable);
        Assert.Empty(web.Requests);
    }

    [Fact]
    public async Task Imports_still_work_without_the_index()
    {
        using var web = new FakeWinGet(_dir.Combine("winget"));
        web.AddPackage("Contoso.Tool", "1.10.0", "nullsoft", Encoding.UTF8.GetBytes("new"));
        using var http = new HttpClient(web);
        using var store = new WinGetIndexStore(_dir.Combine("cache"), http);   // the CDN isn't there
        var library = new PackageLibrary(new PackageRepository(_dir.Combine("Packages")), new WinGetClient(http), null, store);

        var p = await library.ImportAsync("Contoso.Tool", new ImportOptions());
        Assert.Equal("1.10.0", p.Definition.Version);
        Assert.Contains(web.Requests, u => u.Host == "api.github.com");
    }

    [Fact]
    public async Task Says_which_installer_an_import_would_use()
    {
        using var web = new FakeWinGet(_dir.Combine("winget"));
        web.AddPackage("Contoso.Tool", "1.10.0", "nullsoft", Encoding.UTF8.GetBytes("new"));
        web.AddPackage("Contoso.Zipped", "2.0", "zip", Encoding.UTF8.GetBytes("zip"));
        using var http = new HttpClient(web);
        var library = new PackageLibrary(new PackageRepository(_dir.Combine("Packages")), new WinGetClient(http));

        var tool = await library.InspectAsync("Contoso.Tool", new InstallerPreferences());
        Assert.Equal(("Contoso Tool", "1.10.0", "Contoso", "A test tool."), (tool.Name, tool.Version, tool.Publisher, tool.Description));
        Assert.Equal("NSIS (EXE) for x64, installed silently for all users", tool.Installer);
        Assert.Null(tool.Problem);

        var zipped = await library.InspectAsync("Contoso.Zipped", new InstallerPreferences());
        Assert.Null(zipped.Installer);
        Assert.Contains("ZIP installers aren't supported yet", zipped.Problem, StringComparison.Ordinal);
        Assert.DoesNotContain(web.Requests, u => u.Host == "downloads.example.com");
    }
}

/// <summary>
/// The tests read SQLite through WinSqlite, which uses Windows' own winsqlite3.dll. Elsewhere
/// (on Linux or macOS), point it at the system's SQLite library, which has the same interface.
/// </summary>
internal static class SqliteOutsideWindows
{
    [ModuleInitializer]
    internal static void Map()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        NativeLibrary.SetDllImportResolver(typeof(WinSqlite).Assembly, (name, assembly, path) =>
            name == "winsqlite3.dll" && (NativeLibrary.TryLoad("libsqlite3.so.0", out var lib) || NativeLibrary.TryLoad("libsqlite3.dylib", out lib)) ? lib : 0);
    }
}
