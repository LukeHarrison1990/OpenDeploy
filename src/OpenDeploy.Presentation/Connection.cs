using OpenDeploy.Client;

namespace OpenDeploy.Presentation;

/// <summary>Which OpenDeploy Server the console uses.</summary>
/// <param name="Server">A server on another computer (as typed, e.g. deploy01), or null for this computer.</param>
/// <param name="TrustedCertificate">That server's certificate fingerprint, once the user has trusted it.</param>
public sealed record ConnectionSettings(string? Server = null, string? TrustedCertificate = null);

/// <summary>Remembers the console's server, and opens connections (the Windows app provides it).</summary>
public interface IConnectionStore
{
    /// <summary>The OpenDeploy Server is installed on this computer.</summary>
    bool HasLocalServer { get; }

    ConnectionSettings Load();

    void Save(ConnectionSettings settings);

    /// <summary>A client for the server in the settings.</summary>
    IOpenDeployServer Open(ConnectionSettings settings);
}

/// <summary>Choosing the OpenDeploy Server: this computer's, or one on another computer.</summary>
public sealed class ConnectViewModel : DialogViewModel
{
    private readonly Session _session;
    private readonly IConnectionStore _store;
    private readonly bool _firstRun;
    private string _serverName;
    private bool _useThisComputer;
    private string _errorText = string.Empty;

    /// <param name="firstRun">The console has no server yet (none on this computer, and none chosen).</param>
    public ConnectViewModel(Session session, IConnectionStore store, bool firstRun = false)
    {
        _session = session;
        _store = store;
        _firstRun = firstRun;
        var current = store.Load();
        _serverName = current.Server ?? string.Empty;
        _useThisComputer = current.Server is null && store.HasLocalServer;
        ConnectCommand = new AsyncCommand(ConnectAsync, () => _useThisComputer || _serverName.Trim().Length > 0);
    }

    public override string Title => "Connect to the OpenDeploy Server";

    public string IntroText => _firstRun
        ? "There's no OpenDeploy Server on this computer. Enter the name or IP address of the computer it's installed on."
        : "Choose the OpenDeploy Server this console uses.";

    public bool CanUseThisComputer => _store.HasLocalServer;

    public bool UseThisComputer
    {
        get => _useThisComputer;
        set
        {
            if (Set(ref _useThisComputer, value))
            {
                OnPropertyChanged(nameof(UseAnotherComputer));
                ErrorText = string.Empty;
            }
        }
    }

    public bool UseAnotherComputer
    {
        get => !_useThisComputer;
        set => UseThisComputer = !value;
    }

    /// <summary>A name (deploy01), full name (deploy01.school.local), or IP address, with :port if it isn't 8455.</summary>
    public string ServerName
    {
        get => _serverName;
        set
        {
            if (Set(ref _serverName, value ?? string.Empty))
            {
                UseThisComputer = false;
                ErrorText = string.Empty;
            }
        }
    }

    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (Set(ref _errorText, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => _errorText.Length > 0;

    public AsyncCommand ConnectCommand { get; }

    private async Task ConnectAsync()
    {
        ErrorText = string.Empty;
        var settings = _useThisComputer ? new ConnectionSettings() : new ConnectionSettings(_serverName.Trim(), Trusted());
        if (settings.Server is not null)
        {
            try
            {
                ServerClient.AddressFor(settings.Server);
            }
            catch (ArgumentException ex)
            {
                ErrorText = ex.Message;
                return;
            }
        }
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var server = _store.Open(settings);
            try
            {
                _session.Status = await server.GetStatusAsync().ConfigureAwait(true);
                _store.Save(settings);
                _session.Connect(server, settings.Server);
                Close(true);
                return;
            }
            catch (UntrustedCertificateException ex) when (attempt == 0)
            {
                (server as IDisposable)?.Dispose();
                if (!_session.Ui.Confirm(TrustQuestion(ex), Title))
                {
                    ErrorText = "Not connected: the server's certificate wasn't trusted.";
                    return;
                }
                settings = settings with { TrustedCertificate = ex.Fingerprint };
            }
            catch (Exception ex) when (ex is ServerUnavailableException or ServerException or HttpRequestException or TaskCanceledException or UntrustedCertificateException)
            {
                (server as IDisposable)?.Dispose();
                ErrorText = ex.Message;
                return;
            }
        }
    }

    /// <summary>Keep trusting the certificate already trusted for this server (not one trusted for a different server).</summary>
    private string? Trusted()
    {
        var current = _store.Load();
        return current.Server is not null && current.Server.Equals(_serverName.Trim(), StringComparison.OrdinalIgnoreCase) ? current.TrustedCertificate : null;
    }

    public static string TrustQuestion(UntrustedCertificateException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        var n = Environment.NewLine;
        return $"This is the first time this console has connected to {ex.Server}. Its HTTPS certificate is the server's own, which Windows doesn't know yet." +
               $"{n}{n}Certificate fingerprint (SHA-256):{n}{Format.Fingerprint(ex.Fingerprint)}" +
               $"{n}{n}To check it's the right server, run this on the server and compare:{n}opendeploy-server certificate" +
               $"{n}{n}Trust this server and connect?";
    }
}
