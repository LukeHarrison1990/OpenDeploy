using OpenDeploy.Client;

namespace OpenDeploy.Presentation;

/// <summary>What the console remembers about updates, per user.</summary>
/// <param name="SkippedVersion">A release the user chose to skip (its tag), so it isn't offered again.</param>
public sealed record UpdateSettings(string? SkippedVersion = null);

/// <summary>Finding, downloading and installing new OpenDeploy releases (the Windows app provides it).</summary>
public interface IUpdater
{
    /// <summary>The console's own version.</summary>
    Version Current { get; }

    /// <summary>False when an administrator has turned automatic checks off (CheckForUpdates = 0 in the registry).</summary>
    bool AutomaticChecks { get; }

    /// <summary>Whether the OpenDeploy Server is installed on this computer, so the installer updates it too.</summary>
    bool HasLocalServer { get; }

    UpdateSettings Load();

    void Save(UpdateSettings settings);

    /// <summary>The newest release on GitHub, or null if there isn't one.</summary>
    Task<Release?> GetLatestAsync(CancellationToken ct = default);

    /// <summary>Downloads the release's installer, checked against its published hash, and returns where it is.</summary>
    Task<string> DownloadAsync(Release release, IProgress<double> progress, CancellationToken ct = default);

    /// <summary>Starts the installer, then closes the console so its files can be replaced.</summary>
    void InstallAndExit(string installer);
}

/// <summary>
/// Tells the person when there's a newer OpenDeploy: for this console (and the server on this
/// computer), or for the server on another computer. Installs it from GitHub when they say so.
/// </summary>
public sealed class UpdatesViewModel : ObservableObject
{
    /// <summary>How often a console left open checks again.</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    private readonly Session _session;
    private readonly TimeProvider _time;
    private Release? _latest;
    private DateTimeOffset? _lastCheck;
    private bool _dismissed;
    private bool _isWorking;
    private string _progressText = string.Empty;

    public UpdatesViewModel(Session session, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _time = time ?? TimeProvider.System;
        InstallCommand = new AsyncCommand(InstallAsync, () => CanInstall && !_isWorking);
        CheckCommand = new AsyncCommand(() => CheckAsync(manual: true), () => Updater is not null && !_isWorking);
        ReleaseNotesCommand = new Command(() => _session.Ui.Open(_latest!.Page.ToString()), () => _latest is not null);
        SkipCommand = new Command(Skip, () => _latest is not null && !_isWorking);
        DismissCommand = new Command(() => { _dismissed = true; Changed(); }, () => !_isWorking);
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Session.Status) or nameof(Session.RemoteServer))
            {
                Changed();
            }
        };
    }

    private IUpdater? Updater => _session.Updater;

    public AsyncCommand InstallCommand { get; }

    /// <summary>Check for updates now (the sidebar link): says so if there's nothing new.</summary>
    public AsyncCommand CheckCommand { get; }

    public Command ReleaseNotesCommand { get; }

    public Command SkipCommand { get; }

    public Command DismissCommand { get; }

    /// <summary>The newest release found, if any.</summary>
    public Release? Latest => _latest;

    /// <summary>For the sidebar.</summary>
    public string VersionText => Updater is { } u ? $"Console version {ReleaseVersion.Text(u.Current)}" : string.Empty;

    /// <summary>A newer release than this console.</summary>
    public bool IsConsoleBehind => _latest is not null && Updater is { } u && _latest.Version > u.Current;

    /// <summary>The server's version, when the console is connected to one on another computer.</summary>
    private Version? RemoteServerVersion => _session.RemoteServer is not null ? ReleaseVersion.Parse(_session.Status?.Version) : null;

    /// <summary>The server on another computer is older than the newest release.</summary>
    public bool IsServerBehind => _latest is not null && RemoteServerVersion is { } v && v < _latest.Version;

    private bool Skipped => _latest is not null && Updater?.Load().SkippedVersion == _latest.Tag;

    public bool ShowBanner => !_dismissed && !Skipped && (IsConsoleBehind || IsServerBehind);

    /// <summary>The console can download and run the installer itself.</summary>
    public bool CanInstall => IsConsoleBehind && _latest?.Installer is not null;

    public bool IsWorking
    {
        get => _isWorking;
        private set
        {
            if (Set(ref _isWorking, value))
            {
                CommandRequery.Raise();
            }
        }
    }

    public string ProgressText
    {
        get => _progressText;
        private set => Set(ref _progressText, value);
    }

    public string Title => _latest is null ? string.Empty
        : IsConsoleBehind ? $"OpenDeploy {ReleaseVersion.Text(_latest.Version)} is available"
        : $"OpenDeploy {ReleaseVersion.Text(_latest.Version)} is available for the server on {_session.RemoteServer}";

    public string Text
    {
        get
        {
            if (_latest is null || Updater is not { } u)
            {
                return string.Empty;
            }
            var newest = ReleaseVersion.Text(_latest.Version);
            if (!IsConsoleBehind)
            {
                return $"It has version {ReleaseVersion.Text(RemoteServerVersion!)}. To update it, run the new installer on {_session.RemoteServer}.";
            }
            var text = $"You have version {ReleaseVersion.Text(u.Current)}.";
            if (u.HasLocalServer)
            {
                text += " The OpenDeploy Server on this computer is updated at the same time.";
            }
            if (IsServerBehind)
            {
                text += $" The server on {_session.RemoteServer} has version {ReleaseVersion.Text(RemoteServerVersion!)}: run the new installer there too.";
            }
            if (_latest.Installer is null)
            {
                text += " Download it from the release page.";
            }
            return text;
        }
    }

    /// <summary>
    /// Looks for a newer release. Automatic checks (at start-up, then daily) are silent and
    /// respect the administrator's setting; a manual check always runs and says what it found.
    /// </summary>
    public async Task CheckAsync(bool manual)
    {
        if (Updater is not { } updater || (!manual && !updater.AutomaticChecks))
        {
            return;
        }
        _lastCheck = _time.GetUtcNow();
        Release? latest;
        try
        {
            if (manual)
            {
                IsWorking = true;
                _session.StatusText = "Checking for OpenDeploy updates…";
            }
            latest = await updater.GetLatestAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
        {
            if (manual)
            {
                _session.Ui.ShowMessage($"Couldn't check for updates: {ex.Message}", "OpenDeploy updates", MessageKind.Warning);
            }
            return;
        }
        finally
        {
            if (manual)
            {
                IsWorking = false;
                _session.StatusText = "Ready";
            }
        }

        _latest = latest;
        if (manual)
        {
            // Asking again brings back a release that was dismissed or skipped.
            _dismissed = false;
            if (Skipped)
            {
                updater.Save(updater.Load() with { SkippedVersion = null });
            }
        }
        Changed();
        if (manual && !ShowBanner)
        {
            _session.Ui.ShowMessage(latest is null
                ? "There are no OpenDeploy releases on GitHub yet."
                : $"You have the latest version of OpenDeploy ({ReleaseVersion.Text(updater.Current)}).", "OpenDeploy updates");
        }
    }

    /// <summary>For the window's timer: checks again once a day.</summary>
    public Task CheckIfDueAsync() =>
        _lastCheck is { } last && _time.GetUtcNow() - last < CheckInterval ? Task.CompletedTask : CheckAsync(manual: false);

    private void Skip()
    {
        if (_latest is null || Updater is not { } updater)
        {
            return;
        }
        updater.Save(updater.Load() with { SkippedVersion = _latest.Tag });
        Changed();
    }

    private async Task InstallAsync()
    {
        if (_latest is not { Installer: { } installer } release || Updater is not { } updater)
        {
            return;
        }
        var version = ReleaseVersion.Text(release.Version);
        var question = $"Download OpenDeploy {version} ({Format.Size(installer.Size)}) and run its installer?\n\n" +
            "The console closes while it installs. Open it again from the Start menu when it's finished.";
        if (updater.HasLocalServer)
        {
            question += "\n\nThe OpenDeploy Server on this computer is updated too. The installer asks for the password of the account it deploys as.";
            if (_session.RemoteServer is null && _session.Status is { RunningDeployments: > 0 } s)
            {
                question += $"\n\n{Format.Count(s.RunningDeployments, "deployment")} running on this computer will be stopped. You may want to wait until they've finished.";
            }
        }
        if (!_session.Ui.Confirm(question, "Update OpenDeploy"))
        {
            return;
        }

        string path;
        IsWorking = true;
        ProgressText = $"Downloading OpenDeploy {version}…";
        try
        {
            var progress = new Progress<double>(p => ProgressText = $"Downloading OpenDeploy {version}… {p:P0}");
            path = await updater.DownloadAsync(release, progress).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            IsWorking = false;
            ProgressText = string.Empty;
            _session.Ui.ShowMessage($"Couldn't download the update: {ex.Message}\n\nYou can also download it from {release.Page}.", "Update OpenDeploy", MessageKind.Warning);
            return;
        }

        ProgressText = "Starting the installer…";
        try
        {
            updater.InstallAndExit(path);
        }
        catch (InvalidOperationException ex)
        {
            _session.Ui.ShowMessage($"Couldn't start the installer: {ex.Message}\n\nIt's saved at {path}.", "Update OpenDeploy", MessageKind.Warning);
        }
        finally
        {
            IsWorking = false;
            ProgressText = string.Empty;
        }
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(Latest));
        OnPropertyChanged(nameof(IsConsoleBehind));
        OnPropertyChanged(nameof(IsServerBehind));
        OnPropertyChanged(nameof(ShowBanner));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(VersionText));
        CommandRequery.Raise();
    }
}
