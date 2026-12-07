using OpenDeploy.Client;

namespace OpenDeploy.Presentation;

/// <summary>
/// Shared by every screen: the server connection, the status bar and error handling.
/// Screens run their server calls through <see cref="RunAsync"/>, so a problem shows up
/// as a message (or the "not connected" banner) rather than a crash.
/// </summary>
public sealed class Session(IOpenDeployServer server, IUserInterface ui) : ObservableObject
{
    private const string Ready = "Ready";
    private string _statusText = Ready;
    private int _busy;
    private bool _isConnected = true;
    private string? _connectionError;
    private ServerStatus? _status;

    public IOpenDeployServer Server { get; private set; } = server;

    /// <summary>The server's computer when it's another one (as the user typed it), or null for this computer.</summary>
    public string? RemoteServer { get; private set; }

    /// <summary>For the sidebar: where the console is connected.</summary>
    public string ServerLabel => RemoteServer ?? "This computer";

    /// <summary>Remembers and opens server connections (the Windows app sets it; null in some tests).</summary>
    public IConnectionStore? Connections { get; set; }

    /// <summary>Switches to another server (the old client is closed).</summary>
    public void Connect(IOpenDeployServer server, string? remoteServer)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (!ReferenceEquals(server, Server))
        {
            (Server as IDisposable)?.Dispose();
        }
        Server = server;
        RemoteServer = remoteServer;
        Connected();
        OnPropertyChanged(nameof(Server));
        OnPropertyChanged(nameof(RemoteServer));
        OnPropertyChanged(nameof(ServerLabel));
    }

    /// <summary>Uses the server the console was last connected to (at start-up).</summary>
    public void UseRemembered(string? remoteServer)
    {
        RemoteServer = remoteServer;
        OnPropertyChanged(nameof(ServerLabel));
    }

    public IUserInterface Ui { get; } = ui;

    /// <summary>Reads MSI and EXE details on this computer (the Windows app sets it; null elsewhere).</summary>
    public OpenDeploy.Core.Packages.IInstallerDetailsReader? InstallerReader { get; set; }

    /// <summary>Checks GitHub for new OpenDeploy releases and installs them (the Windows app sets it; null in tests).</summary>
    public IUpdater? Updater { get; set; }

    /// <summary>PDQ Deploy on this computer, for importing its packages (null if not available).</summary>
    public IPdqDeploy? PdqDeploy { get; set; }

    public string StatusText
    {
        get => _statusText;
        set => Set(ref _statusText, value);
    }

    public bool IsBusy => _busy > 0;

    public bool IsConnected
    {
        get => _isConnected;
        private set => Set(ref _isConnected, value);
    }

    /// <summary>Why the server can't be reached, for the banner.</summary>
    public string? ConnectionError
    {
        get => _connectionError;
        private set => Set(ref _connectionError, value);
    }

    public ServerStatus? Status
    {
        get => _status;
        set
        {
            if (Set(ref _status, value))
            {
                OnPropertyChanged(nameof(ServerText));
            }
        }
    }

    /// <summary>For the sidebar: which server, and the account deployments run as.</summary>
    public string ServerText => _status is null
        ? "Not connected"
        : $"Server: {_status.Computer}\nDeploys as {_status.Account}\nVersion {_status.Version}";

    /// <summary>Runs server work with a status message. False if it failed (the problem has been shown).</summary>
    public async Task<bool> RunAsync(string status, Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var text = status + "…";
        StatusText = text;
        _busy++;
        OnPropertyChanged(nameof(IsBusy));
        try
        {
            await work().ConfigureAwait(true);
            Connected();
            return true;
        }
        catch (ServerUnavailableException ex)
        {
            Disconnected(ex);
            return false;
        }
        catch (UntrustedCertificateException ex)
        {
            Disconnected(ex);
            return false;
        }
        catch (ServerException ex)
        {
            Connected();
            Ui.ShowMessage(ex.Message, "OpenDeploy", MessageKind.Warning);
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or InvalidOperationException or FormatException or UnauthorizedAccessException)
        {
            Ui.ShowMessage(ex.Message, "OpenDeploy", MessageKind.Error);
            return false;
        }
        finally
        {
            _busy--;
            OnPropertyChanged(nameof(IsBusy));
            if (StatusText == text)
            {
                StatusText = Ready;
            }
        }
    }

    /// <summary>Background refreshes: no status text and no message boxes, but connection problems still show.</summary>
    public async Task<bool> RunQuietlyAsync(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        try
        {
            await work().ConfigureAwait(true);
            Connected();
            return true;
        }
        catch (ServerUnavailableException ex)
        {
            Disconnected(ex);
            return false;
        }
        catch (UntrustedCertificateException ex)
        {
            Disconnected(ex);
            return false;
        }
        catch (Exception ex) when (ex is ServerException or HttpRequestException or IOException or TaskCanceledException)
        {
            return false;
        }
    }

    private void Connected()
    {
        IsConnected = true;
        ConnectionError = null;
    }

    private void Disconnected(UntrustedCertificateException ex)
    {
        IsConnected = false;
        ConnectionError = $"The certificate of {ex.Server} isn't the one you trusted. If the server was reinstalled, use Change server to check and trust its new one.";
        StatusText = "Not connected to the OpenDeploy Server";
    }

    private void Disconnected(ServerUnavailableException ex)
    {
        IsConnected = false;
        ConnectionError = RemoteServer is null && Connections is { HasLocalServer: false }
            ? "There's no OpenDeploy Server on this computer. Use Change server to connect to the one on your network."
            : ex.Message;
        StatusText = "Not connected to the OpenDeploy Server";
    }
}
