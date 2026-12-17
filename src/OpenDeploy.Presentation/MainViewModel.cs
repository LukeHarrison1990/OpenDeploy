using System.Collections.ObjectModel;
using OpenDeploy.Client;

namespace OpenDeploy.Presentation;

public enum Screen
{
    Packages,
    Library,
    Deployments,
    Inventory,
}

/// <summary>The main window: the sidebar, toolbar and status bar around the screens.</summary>
public sealed class MainViewModel : ObservableObject
{
    public const string HelpUrl = "https://lukeharrison1990.github.io/OpenDeploy/guide/";
    private Screen _screen = Screen.Packages;
    private bool _loaded;

    public MainViewModel(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        Session = session;
        Packages = new PackagesViewModel(session, DeployAsync);
        Library = new LibraryViewModel(session, RefreshPackagesAsync);
        Deployments = new DeploymentsViewModel(session, DeployAsync);
        Inventory = new InventoryViewModel(session, DeployAsync);
        Inventory.DeploymentsStarted += async (_, _) =>
        {
            Screen = Screen.Deployments;
            await Session.RunQuietlyAsync(async () =>
            {
                Session.Status = await Session.Server.GetStatusAsync().ConfigureAwait(true);
                await Deployments.LoadAsync().ConfigureAwait(true);
            }).ConfigureAwait(true);
        };
        Updates = new UpdatesViewModel(session);
        RefreshCommand = new AsyncCommand(RefreshAsync);
        DeployCommand = new AsyncCommand(() => _screen == Screen.Packages && Packages.Selected is not null
            ? Packages.DeployCommand.ExecuteAsync()
            : DeployAsync(null, null), () => Session.IsConnected);
        OpenDataFolderCommand = new Command(() => Session.Ui.Open(Session.Status!.DataRoot), () => Session.Status is not null);
        HelpCommand = new Command(() => Session.Ui.Open(HelpUrl));
        ChangeServerCommand = new AsyncCommand(() => ChooseServerAsync(firstRun: false), () => Session.Connections is not null);
        Deployments.Finished += (_, row) => _ = AddNoticeAsync(row.Id);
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

    public InventoryViewModel Inventory { get; }

    /// <summary>New OpenDeploy releases, for the banner and the sidebar.</summary>
    public UpdatesViewModel Updates { get; }

    public AsyncCommand RefreshCommand { get; }

    /// <summary>Messages about finished deployments, newest first.</summary>
    public ObservableCollection<Notice> Notices { get; } = [];

    /// <summary>Raised when a notice is added, so the window can flash if it's in the background.</summary>
    public event EventHandler<Notice>? NoticeAdded;

    public AsyncCommand DeployCommand { get; }

    public Command OpenDataFolderCommand { get; }

    public Command HelpCommand { get; }

    /// <summary>Connects to another OpenDeploy Server (or this computer's).</summary>
    public AsyncCommand ChangeServerCommand { get; }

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
                OnPropertyChanged(nameof(ShowInventory));
                if (value == Screen.Library)
                {
                    _ = Session.RunAsync("Loading the package library", () => Library.LoadAsync(Packages.All));
                }
                else if (value == Screen.Inventory)
                {
                    _ = Session.RunAsync("Loading the inventory", Inventory.LoadAsync);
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

    public bool ShowInventory
    {
        get => _screen == Screen.Inventory;
        set
        {
            if (value)
            {
                Screen = Screen.Inventory;
            }
        }
    }

    public bool HasRunning => Session.IsConnected && Session.Status is { RunningDeployments: > 0 };

    public string RunningText => Session.Status is { RunningDeployments: > 0 } s ? $"{s.RunningDeployments} running" : string.Empty;

    /// <summary>
    /// Loads everything when the window opens. With no server on this computer and none chosen yet,
    /// asks for one first. Then looks for a new OpenDeploy release.
    /// </summary>
    public async Task StartAsync()
    {
        if (Session.Connections is { HasLocalServer: false } c && c.Load().Server is null)
        {
            await ChooseServerAsync(firstRun: true).ConfigureAwait(true);
        }
        else
        {
            await RefreshAsync().ConfigureAwait(true);
        }
        await Updates.CheckIfDueAsync().ConfigureAwait(true);
    }

    private async Task ChooseServerAsync(bool firstRun)
    {
        var connect = new ConnectViewModel(Session, Session.Connections!, firstRun);
        Session.Ui.ShowDialog(connect);
        // Load whichever server is in use now (a new one, or the old one if cancelled).
        Notices.Clear();
        await RefreshAsync().ConfigureAwait(true);
    }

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
            if (_screen == Screen.Inventory)
            {
                await Inventory.LoadAsync().ConfigureAwait(true);
            }
            _loaded = true;
        }).ConfigureAwait(true);
        OnPropertyChanged(nameof(HasRunning));
        OnPropertyChanged(nameof(RunningText));
    }

    /// <summary>Called every few seconds by the window's timer.</summary>
    public async Task TickAsync()
    {
        await Updates.CheckIfDueAsync().ConfigureAwait(true);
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
        if (_screen == Screen.Inventory)
        {
            await Session.RunQuietlyAsync(Inventory.TickAsync).ConfigureAwait(true);
        }
        OnPropertyChanged(nameof(HasRunning));
        OnPropertyChanged(nameof(RunningText));
    }

    /// <summary>Tells the person how a deployment went, once it has finished.</summary>
    private async Task AddNoticeAsync(string id)
    {
        DeploymentView? view = null;
        await Session.RunQuietlyAsync(async () => view = await Session.Server.GetDeploymentAsync(id).ConfigureAwait(true)).ConfigureAwait(true);
        if (view is null || Notices.Any(n => n.DeploymentId == id))
        {
            return;
        }
        var notice = Notice.For(view, ShowNoticeAsync, n => Notices.Remove(n));
        Notices.Insert(0, notice);
        while (Notices.Count > 3)
        {
            Notices.RemoveAt(Notices.Count - 1);
        }
        NoticeAdded?.Invoke(this, notice);
    }

    private async Task ShowNoticeAsync(Notice notice)
    {
        Notices.Remove(notice);
        Screen = Screen.Deployments;
        await Session.RunQuietlyAsync(() => Deployments.LoadAsync(notice.DeploymentId)).ConfigureAwait(true);
        // Start with the first computer that had a problem.
        Deployments.SelectedTarget = Deployments.Targets.FirstOrDefault(t => t.Status is "Failed" or "Cancelled" or "Offline") ?? Deployments.SelectedTarget;
    }

    private async Task RefreshPackagesAsync()
    {
        await Session.RunAsync("Loading packages", Packages.LoadAsync).ConfigureAwait(true);
        Library.MarkImported(Packages.All);
    }

    /// <summary>Opens the Deploy dialog; if a deployment starts, shows it on the Deployments screen.</summary>
    private async Task DeployAsync(DeploySelection? selection, IReadOnlyList<string>? computers)
    {
        var names = Packages.All.Select(p => p.Name).ToList();
        if (names.Count == 0)
        {
            Session.Ui.ShowMessage("There are no packages yet. Import one from the Package Library first.", "Deploy");
            return;
        }
        var dialog = new DeployViewModel(Session, names, Packages.Groups, selection, computers);
        var ok = Session.Ui.ShowDialog(dialog);
        if (!ok || dialog.StartedId is null)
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
