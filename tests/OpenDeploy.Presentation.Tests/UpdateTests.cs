using System.Net;
using System.Security.Cryptography;
using System.Text;
using OpenDeploy.Client;
using OpenDeploy.Presentation;

namespace OpenDeploy.Presentation.Tests;

/// <summary>Finding new OpenDeploy releases on GitHub, and installing them from the console.</summary>
public sealed class UpdateTests
{
    private readonly FakeUi _ui = new();
    private readonly FakeServer _server = new();
    private readonly FakeUpdater _updater = new();
    private readonly FakeTime _time = new();
    private readonly Session _session;
    private readonly UpdatesViewModel _updates;

    public UpdateTests()
    {
        _session = new Session(_server, _ui) { Updater = _updater };
        _updates = new UpdatesViewModel(_session, _time);
    }

    private static Release ReleaseOf(string tag, bool installer = true) => new(
        ReleaseVersion.Parse(tag)!, tag, "OpenDeploy " + tag, "What's new", new Uri("https://github.com/LukeHarrison1990/OpenDeploy/releases/tag/" + tag), null,
        installer ? new ReleaseAsset($"OpenDeploy-{tag[1..]}.msi", new Uri("https://example.com/x.msi"), 12_000_000, "AB") : null);

    // ---- Versions ----

    [Theory]
    [InlineData("v0.2.0", "0.2.0")]
    [InlineData("0.1.1", "0.1.1")]
    [InlineData("0.1.1+5f3c2a1", "0.1.1")]
    [InlineData("v1.0.0-beta.2", "1.0.0")]
    [InlineData("0.2", "0.2.0")]
    [InlineData("1", "1.0.0")]
    public void Reads_release_versions(string text, string expected) =>
        Assert.Equal(Version.Parse(expected), ReleaseVersion.Parse(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    public void Ignores_text_that_isnt_a_version(string? text) => Assert.Null(ReleaseVersion.Parse(text));

    // ---- GitHub's release JSON ----

    private const string ReleaseJson = """
        {
          "tag_name": "v0.2.0", "name": "OpenDeploy 0.2.0", "body": "Scheduling.", "draft": false, "prerelease": false,
          "html_url": "https://github.com/LukeHarrison1990/OpenDeploy/releases/tag/v0.2.0",
          "published_at": "2027-01-15T10:00:00Z",
          "assets": [
            { "name": "OpenDeploy-0.2.0-win-x64.zip", "size": 50, "browser_download_url": "https://github.com/x/OpenDeploy-0.2.0-win-x64.zip", "digest": "sha256:11" },
            { "name": "OpenDeploy-0.2.0.msi", "size": 12345, "browser_download_url": "https://github.com/x/OpenDeploy-0.2.0.msi", "digest": "sha256:abcdef" }
          ]
        }
        """;

    [Fact]
    public void Reads_a_release_and_finds_its_installer()
    {
        var r = GitHubReleases.Parse(ReleaseJson)!;
        Assert.Equal(new Version(0, 2, 0), r.Version);
        Assert.Equal("v0.2.0", r.Tag);
        Assert.Equal("OpenDeploy 0.2.0", r.Name);
        Assert.Equal("Scheduling.", r.Notes);
        Assert.Equal(new DateTimeOffset(2027, 1, 15, 10, 0, 0, TimeSpan.Zero), r.Published);
        Assert.Equal("OpenDeploy-0.2.0.msi", r.Installer!.Name);
        Assert.Equal(12345, r.Installer.Size);
        Assert.Equal("ABCDEF", r.Installer.Sha256);
    }

    [Fact]
    public void Ignores_pre_releases_and_releases_without_an_msi()
    {
        Assert.Null(GitHubReleases.Parse(ReleaseJson.Replace("\"prerelease\": false", "\"prerelease\": true", StringComparison.Ordinal)));
        var noMsi = GitHubReleases.Parse(ReleaseJson.Replace(".msi\"", ".txt\"", StringComparison.Ordinal))!;
        Assert.Null(noMsi.Installer);
    }

    [Fact]
    public void An_asset_without_a_published_hash_has_none()
    {
        var r = GitHubReleases.Parse(ReleaseJson.Replace("\"sha256:abcdef\"", "null", StringComparison.Ordinal))!;
        Assert.Null(r.Installer!.Sha256);
    }

    [Fact]
    public async Task Asks_GitHub_for_the_latest_release()
    {
        var handler = new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson) });
        using var http = new HttpClient(handler);
        var r = await new GitHubReleases(http).GetLatestAsync();
        Assert.Equal("v0.2.0", r!.Tag);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.github.com/repos/LukeHarrison1990/OpenDeploy/releases/latest", request.RequestUri!.ToString());
        Assert.True(request.Headers.UserAgent.Count > 0);
    }

    [Fact]
    public async Task No_releases_yet_is_not_an_error()
    {
        using var http = new HttpClient(new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        Assert.Null(await new GitHubReleases(http).GetLatestAsync());
    }

    [Fact]
    public async Task Explains_GitHubs_rate_limit()
    {
        using var http = new HttpClient(new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)));
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => new GitHubReleases(http).GetLatestAsync());
        Assert.Contains("Try again in an hour", ex.Message, StringComparison.Ordinal);
    }

    // ---- Downloading ----

    private static readonly byte[] Msi = Encoding.ASCII.GetBytes("not really an MSI, but it'll do");

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static HttpClient Serving(byte[] bytes) =>
        new(new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }));

    [Fact]
    public async Task Keeps_a_download_whose_hash_matches()
    {
        var path = Path.Combine(Path.GetTempPath(), "od-update-" + Guid.NewGuid().ToString("N"), "OpenDeploy-0.2.0.msi");
        using var http = Serving(Msi);
        var reported = new List<double>();
        await new GitHubReleases(http).DownloadAsync(new ReleaseAsset("OpenDeploy-0.2.0.msi", new Uri("https://example.com/a.msi"), Msi.Length, Hash(Msi).ToLowerInvariant()), path,
            new SyncProgress(reported.Add));
        Assert.Equal(Msi, File.ReadAllBytes(path));
        Assert.False(File.Exists(path + ".download"));
        Assert.Equal(1, reported[^1]);
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }

    [Fact]
    public async Task Refuses_a_download_whose_hash_doesnt_match()
    {
        var path = Path.Combine(Path.GetTempPath(), "od-update-" + Guid.NewGuid().ToString("N"), "OpenDeploy-0.2.0.msi");
        using var http = Serving(Msi);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => new GitHubReleases(http).DownloadAsync(
            new ReleaseAsset("OpenDeploy-0.2.0.msi", new Uri("https://example.com/a.msi"), Msi.Length, Hash([1, 2, 3])), path));
        Assert.Contains("doesn't match", ex.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".download"));
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }

    [Fact]
    public async Task Refuses_an_asset_without_a_published_hash()
    {
        using var http = Serving(Msi);
        await Assert.ThrowsAsync<InvalidDataException>(() => new GitHubReleases(http).DownloadAsync(
            new ReleaseAsset("OpenDeploy-0.2.0.msi", new Uri("https://example.com/a.msi"), Msi.Length, null), Path.Combine(Path.GetTempPath(), "never.msi")));
    }

    // ---- The console ----

    [Fact]
    public async Task Offers_a_newer_release()
    {
        _updater.Latest = ReleaseOf("v0.2.0");
        await _updates.CheckAsync(manual: false);
        Assert.True(_updates.ShowBanner);
        Assert.True(_updates.CanInstall);
        Assert.Equal("OpenDeploy 0.2.0 is available", _updates.Title);
        Assert.Equal("You have version 0.1.1.", _updates.Text);
        Assert.Empty(_ui.Messages);
    }

    [Fact]
    public async Task Says_the_server_on_this_computer_is_updated_too()
    {
        _updater.HasLocalServer = true;
        _updater.Latest = ReleaseOf("v0.2.0");
        await _updates.CheckAsync(manual: false);
        Assert.Contains("The OpenDeploy Server on this computer is updated at the same time.", _updates.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Says_nothing_when_up_to_date_unless_asked()
    {
        _updater.Latest = ReleaseOf("v0.1.1");
        await _updates.CheckAsync(manual: false);
        Assert.False(_updates.ShowBanner);
        Assert.Empty(_ui.Messages);

        await _updates.CheckCommand.ExecuteAsync();
        Assert.Equal("You have the latest version of OpenDeploy (0.1.1).", Assert.Single(_ui.Messages).Text);
    }

    [Fact]
    public async Task A_failed_check_is_quiet_unless_asked()
    {
        _updater.Error = new HttpRequestException("No route to host.");
        await _updates.CheckAsync(manual: false);
        Assert.Empty(_ui.Messages);

        await _updates.CheckAsync(manual: true);
        Assert.Equal("Couldn't check for updates: No route to host.", Assert.Single(_ui.Messages).Text);
        Assert.False(_updates.IsWorking);
    }

    [Fact]
    public async Task An_administrator_can_turn_automatic_checks_off()
    {
        _updater.Automatic = false;
        _updater.Latest = ReleaseOf("v0.2.0");
        await _updates.CheckAsync(manual: false);
        Assert.Equal(0, _updater.Checks);
        Assert.False(_updates.ShowBanner);

        // Checking by hand still works.
        await _updates.CheckAsync(manual: true);
        Assert.True(_updates.ShowBanner);
    }

    [Fact]
    public async Task Checks_again_once_a_day()
    {
        _updater.Latest = ReleaseOf("v0.1.1");
        await _updates.CheckIfDueAsync();
        await _updates.CheckIfDueAsync();
        Assert.Equal(1, _updater.Checks);

        _time.Now += TimeSpan.FromHours(23);
        await _updates.CheckIfDueAsync();
        Assert.Equal(1, _updater.Checks);

        _time.Now += TimeSpan.FromHours(2);
        _updater.Latest = ReleaseOf("v0.2.0");
        await _updates.CheckIfDueAsync();
        Assert.Equal(2, _updater.Checks);
        Assert.True(_updates.ShowBanner);
    }

    [Fact]
    public async Task A_skipped_version_isnt_offered_again_until_asked()
    {
        _updater.Latest = ReleaseOf("v0.2.0");
        await _updates.CheckAsync(manual: false);
        _updates.SkipCommand.Execute(null);
        Assert.False(_updates.ShowBanner);
        Assert.Equal("v0.2.0", _updater.Settings.SkippedVersion);

        // Another console start: still skipped.
        var again = new UpdatesViewModel(_session, _time);
        await again.CheckAsync(manual: false);
        Assert.False(again.ShowBanner);

        // A newer one is offered.
        _updater.Latest = ReleaseOf("v0.2.1");
        await again.CheckAsync(manual: false);
        Assert.True(again.ShowBanner);
    }

    [Fact]
    public async Task Checking_by_hand_brings_back_a_skipped_version()
    {
        _updater.Latest = ReleaseOf("v0.2.0");
        await _updates.CheckAsync(manual: false);
        _updates.SkipCommand.Execute(null);
        await _updates.CheckCommand.ExecuteAsync();
        Assert.True(_updates.ShowBanner);
        Assert.Null(_updater.Settings.SkippedVersion);
        Assert.Empty(_ui.Messages);
    }

    [Fact]
    public async Task Not_now_hides_the_banner_until_the_next_check_by_hand()
    {
        _updater.Latest = ReleaseOf("v0.2.0");
        await _updates.CheckAsync(manual: false);
        _updates.DismissCommand.Execute(null);
        Assert.False(_updates.ShowBanner);
        Assert.Null(_updater.Settings.SkippedVersion);
    }

    [Fact]
    public async Task Tells_you_when_the_server_on_another_computer_is_behind()
    {
        _session.Connect(_server, "deploy01");
        _session.Status = _server.Status with { Version = "0.1.1+abc" };
        _updater.Current = new Version(0, 2, 0);
        _updater.Latest = ReleaseOf("v0.2.0");
        await _updates.CheckAsync(manual: false);
        Assert.True(_updates.ShowBanner);
        Assert.False(_updates.CanInstall);
        Assert.Equal("OpenDeploy 0.2.0 is available for the server on deploy01", _updates.Title);
        Assert.Equal("It has version 0.1.1. To update it, run the new installer on deploy01.", _updates.Text);
    }

    [Fact]
    public async Task Mentions_the_server_too_when_both_are_behind()
    {
        _session.Connect(_server, "deploy01");
        _session.Status = _server.Status with { Version = "0.1.1" };
        _updater.Latest = ReleaseOf("v0.2.0");
        await _updates.CheckAsync(manual: false);
        Assert.Equal("You have version 0.1.1. The server on deploy01 has version 0.1.1: run the new installer there too.", _updates.Text);
    }

    [Fact]
    public async Task A_release_without_an_installer_points_to_its_page()
    {
        _updater.Latest = ReleaseOf("v0.2.0", installer: false);
        await _updates.CheckAsync(manual: false);
        Assert.False(_updates.CanInstall);
        Assert.EndsWith("Download it from the release page.", _updates.Text, StringComparison.Ordinal);
        _updates.ReleaseNotesCommand.Execute(null);
        Assert.Equal("https://github.com/LukeHarrison1990/OpenDeploy/releases/tag/v0.2.0", Assert.Single(_ui.Opened));
    }

    [Fact]
    public async Task Installs_after_asking()
    {
        _updater.Latest = ReleaseOf("v0.2.0");
        await _updates.CheckAsync(manual: false);
        await _updates.InstallCommand.ExecuteAsync();
        Assert.StartsWith("Download OpenDeploy 0.2.0 (", Assert.Single(_ui.Questions), StringComparison.Ordinal);
        Assert.Equal("v0.2.0", _updater.Downloaded!.Tag);
        Assert.Equal(@"C:\Temp\OpenDeploy\OpenDeploy-0.2.0.msi", _updater.Installed);
    }

    [Fact]
    public async Task Does_nothing_if_you_say_no()
    {
        _ui.Answer = false;
        _updater.Latest = ReleaseOf("v0.2.0");
        await _updates.CheckAsync(manual: false);
        await _updates.InstallCommand.ExecuteAsync();
        Assert.Null(_updater.Downloaded);
        Assert.Null(_updater.Installed);
    }

    [Fact]
    public async Task Warns_that_running_deployments_on_this_computer_will_stop()
    {
        _updater.HasLocalServer = true;
        _session.Status = _server.Status with { RunningDeployments = 2 };
        _updater.Latest = ReleaseOf("v0.2.0");
        await _updates.CheckAsync(manual: false);
        await _updates.InstallCommand.ExecuteAsync();
        var question = Assert.Single(_ui.Questions);
        Assert.Contains("The OpenDeploy Server on this computer is updated too.", question, StringComparison.Ordinal);
        Assert.Contains("2 deployments running on this computer will be stopped.", question, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Explains_a_download_that_failed()
    {
        _updater.Latest = ReleaseOf("v0.2.0");
        _updater.DownloadError = new InvalidDataException("The downloaded OpenDeploy-0.2.0.msi doesn't match the checksum.");
        await _updates.CheckAsync(manual: false);
        await _updates.InstallCommand.ExecuteAsync();
        var message = Assert.Single(_ui.Messages);
        Assert.StartsWith("Couldn't download the update: The downloaded OpenDeploy-0.2.0.msi doesn't match", message.Text, StringComparison.Ordinal);
        Assert.Contains("releases/tag/v0.2.0", message.Text, StringComparison.Ordinal);
        Assert.Null(_updater.Installed);
        Assert.False(_updates.IsWorking);
    }

    [Fact]
    public void Shows_the_consoles_version_in_the_sidebar() =>
        Assert.Equal("Console version 0.1.1", _updates.VersionText);

    [Fact]
    public async Task Without_an_updater_nothing_happens()
    {
        var updates = new UpdatesViewModel(new Session(_server, _ui), _time);
        await updates.CheckAsync(manual: true);
        Assert.False(updates.ShowBanner);
        Assert.Equal(string.Empty, updates.VersionText);
        Assert.False(updates.CheckCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_main_window_checks_when_it_starts()
    {
        _updater.Latest = ReleaseOf("v0.2.0");
        var main = new MainViewModel(_session);
        await main.StartAsync();
        Assert.Equal(1, _updater.Checks);
        Assert.True(main.Updates.ShowBanner);
    }

    // ---- Fakes ----

    private sealed class FakeUpdater : IUpdater
    {
        public Version Current { get; set; } = new(0, 1, 1);

        public bool Automatic { get; set; } = true;

        public bool AutomaticChecks => Automatic;

        public bool HasLocalServer { get; set; }

        public UpdateSettings Settings { get; set; } = new();

        public Release? Latest { get; set; }

        public Exception? Error { get; set; }

        public Exception? DownloadError { get; set; }

        public int Checks { get; private set; }

        public Release? Downloaded { get; private set; }

        public string? Installed { get; private set; }

        public UpdateSettings Load() => Settings;

        public void Save(UpdateSettings settings) => Settings = settings;

        public Task<Release?> GetLatestAsync(CancellationToken ct = default)
        {
            Checks++;
            return Error is not null ? Task.FromException<Release?>(Error) : Task.FromResult(Latest);
        }

        public Task<string> DownloadAsync(Release release, IProgress<double> progress, CancellationToken ct = default)
        {
            if (DownloadError is not null)
            {
                return Task.FromException<string>(DownloadError);
            }
            Downloaded = release;
            return Task.FromResult(@"C:\Temp\OpenDeploy\" + release.Installer!.Name);
        }

        public void InstallAndExit(string installer) => Installed = installer;
    }

    private sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 20, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    /// <summary>Reports straight away, unlike Progress, which posts to a synchronisation context.</summary>
    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
