using OpenDeploy.Client;

namespace OpenDeploy.Presentation;

public enum Screen
{
    Packages,
    Library,
    Deployments,
}

/// <summary>The main window: the sidebar, toolbar and status bar around the three screens.</summary>
public sealed class MainViewModel : ObservableObject
{
    public const string HelpUrl = "https://github.com/LukeHarrison1990/OpenDeploy#readme";
    private Screen _screen = Screen.Packages;
    private bool _loaded;

    public MainViewModel(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        Session = session;
        Packages = new PackagesViewModel(session, DeployAsync);
        Library = new LibraryViewModel(session, RefreshPackagesAsync);
        Deployments = new DeploymentsViewModel(session, DeployAsync);
        RefreshCommand = new AsyncCommand(RefreshAsync);
        DeployCommand = new AsyncCommand(() => DeployAsync(_screen == Screen.Packages ? Packages.Selected?.Name : null, null), () => Session.IsConnected);
        OpenDataFolderCommand = new Command(() => Session.Ui.Open(Session.Status!.DataRoot), () => Session.Status is not null);
        HelpCommand = new Command(() => Session.Ui.Open(HelpUrl));
        Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Session.IsConnected) or nameof(Session.Status))
            {
                OnPropertyChanged(nameof(RunningText));
                OnPropertyChanged(nameof(HasRunning));
            }
        };
    }

    public Session Session { get; }

    public PackagesViewModel Packages { get; }

    public LibraryViewModel Library { get; }

    public DeploymentsViewModel Deployments { get; }

    public AsyncCommand RefreshCommand { get; }

    public AsyncCommand DeployCommand { get; }

    public Command OpenDataFolderCommand { get; }

    public Command HelpCommand { get; }

    public Screen Screen
    {
        get => _screen;
        set
        {
            if (Set(ref _screen, value))
            {
                OnPropertyChanged(nameof(ShowPackages));
                OnPropertyChanged(nameof(ShowLibrary));
                OnPropertyChanged(nameof(ShowDeployments));
                if (value == Screen.Library)
                {
                    _ = Session.RunAsync("Loading the package library", () => Library.LoadAsync(Packages.All));
                }
            }
        }
    }

    // For the sidebar's radio buttons.
    public bool ShowPackages
    {
        get => _screen == Screen.Packages;
        set
        {
            if (value)
            {
                Screen = Screen.Packages;
            }
        }
    }

    public bool ShowLibrary
    {
        get => _screen == Screen.Library;
        set
        {
            if (value)
            {
                Screen = Screen.Library;
            }
        }
    }

    public bool ShowDeployments
    {
        get => _screen == Screen.Deployments;
        set
        {
            if (value)
            {
                Screen = Screen.Deployments;
            }
        }
    }

    public bool HasRunning => Session.IsConnected && Session.Status is { RunningDeployments: > 0 };

    public string RunningText => Session.Status is { RunningDeployments: > 0 } s ? $"{s.RunningDeployments} running" : string.Empty;

    /// <summary>Loads everything when the window opens.</summary>
    public Task StartAsync() => RefreshAsync();

    /// <summary>Reloads everything (F5, the Refresh button, and Retry on the banner).</summary>
    public async Task RefreshAsync()
    {
        await Session.RunAsync("Connecting to the OpenDeploy Server", async () =>
        {
            Session.Status = await Session.Server.GetStatusAsync().ConfigureAwait(true);
            await Packages.LoadAsync().ConfigureAwait(true);
            await Deployments.LoadAsync().ConfigureAwait(true);
            if (_screen == Screen.Library || _loaded)
            {
                await Library.LoadAsync(Packages.All).ConfigureAwait(true);
            }
            _loaded = true;
        }).ConfigureAwait(true);
        OnPropertyChanged(nameof(HasRunning));
        OnPropertyChanged(nameof(RunningText));
    }

    /// <summary>Called every few seconds by the window's timer.</summary>
    public async Task TickAsync()
    {
        if (!Session.IsConnected)
        {
            // Quietly reconnect when the service comes back.
            if (await Session.RunQuietlyAsync(async () => Session.Status = await Session.Server.GetStatusAsync().ConfigureAwait(true)).ConfigureAwait(true))
            {
                await RefreshAsync().ConfigureAwait(true);
            }
            return;
        }
        var before = Session.Status?.RunningDeployments ?? 0;
        await Session.RunQuietlyAsync(async () => Session.Status = await Session.Server.GetStatusAsync().ConfigureAwait(true)).ConfigureAwait(true);
        var now = Session.Status?.RunningDeployments ?? 0;
        if (Deployments.AnyRunning || now != before)
        {
            // Something started elsewhere (e.g. from the command line) or finished.
            await Session.RunQuietlyAsync(() => Deployments.LoadAsync()).ConfigureAwait(true);
        }
        OnPropertyChanged(nameof(HasRunning));
        OnPropertyChanged(nameof(RunningText));
    }

    private async Task RefreshPackagesAsync()
    {
        await Session.RunAsync("Loading packages", Packages.LoadAsync).ConfigureAwait(true);
        Library.MarkImported(Packages.All);
    }

    /// <summary>Opens the Deploy dialog; if a deployment starts, shows it on the Deployments screen.</summary>
    private async Task DeployAsync(string? package, IReadOnlyList<string>? computers)
    {
        var names = Packages.All.Select(p => p.Name).ToList();
        if (names.Count == 0)
        {
            Session.Ui.ShowMessage("There are no packages yet. Import one from the Package Library first.", "Deploy");
            return;
        }
        var dialog = new DeployViewModel(Session, names, package, computers);
        if (!Session.Ui.ShowDialog(dialog) || dialog.StartedId is null)
        {
            return;
        }
        Screen = Screen.Deployments;
        await Session.RunQuietlyAsync(async () =>
        {
            Session.Status = await Session.Server.GetStatusAsync().ConfigureAwait(true);
            await Deployments.LoadAsync(dialog.StartedId).ConfigureAwait(true);
        }).ConfigureAwait(true);
        OnPropertyChanged(nameof(HasRunning));
        OnPropertyChanged(nameof(RunningText));
    }
}
