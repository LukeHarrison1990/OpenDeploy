using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using OpenDeploy.Client;
using OpenDeploy.Presentation;

namespace OpenDeploy.Presentation.Tests;

/// <summary>Connecting the console to a server on another computer.</summary>
public sealed class ConnectTests
{
    private readonly FakeUi _ui = new();
    private readonly FakeStore _store = new();
    private readonly FakeServer _local = new() { Down = true };
    private readonly Session _session;
    private readonly MainViewModel _main;

    public ConnectTests()
    {
        _session = new Session(_local, _ui) { Connections = _store };
        _main = new MainViewModel(_session);
    }

    private sealed class FakeStore : IConnectionStore
    {
        public bool HasLocalServer { get; set; }

        public ConnectionSettings Saved { get; set; } = new();

        public List<ConnectionSettings> Opened { get; } = [];

        /// <summary>What each open returns, in turn.</summary>
        public Queue<FakeServer> Servers { get; } = new();

        public ConnectionSettings Load() => Saved;

        public void Save(ConnectionSettings settings) => Saved = settings;

        public IOpenDeployServer Open(ConnectionSettings settings)
        {
            Opened.Add(settings);
            return Servers.Dequeue();
        }
    }

    private static UntrustedCertificateException Untrusted()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=deploy01.school.local, O=OpenDeploy Server", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var cert = request.CreateSelfSigned(DateTimeOffset.Now, DateTimeOffset.Now.AddYears(1));
        return new UntrustedCertificateException("deploy01", cert, new InvalidOperationException("untrusted"));
    }

    [Fact]
    public async Task Asks_for_the_server_when_this_computer_has_none()
    {
        var remote = new FakeServer();
        _store.Servers.Enqueue(remote);
        _ui.OnDialog = d =>
        {
            var connect = Assert.IsType<ConnectViewModel>(d);
            Assert.Contains("There's no OpenDeploy Server on this computer", connect.IntroText, StringComparison.Ordinal);
            Assert.False(connect.CanUseThisComputer);
            Assert.False(connect.ConnectCommand.CanExecute(null));
            connect.ServerName = "deploy01";
            connect.ConnectCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };

        await _main.StartAsync();

        Assert.Equal(new ConnectionSettings("deploy01"), _store.Saved);
        Assert.Same(remote, _session.Server);
        Assert.Equal("deploy01", _session.ServerLabel);
        Assert.True(_session.IsConnected);
        Assert.Equal(3, _main.Packages.Items.Count(i => !i.IsGroup));   // loaded from the new server
    }

    [Fact]
    public async Task Shows_the_certificate_and_remembers_it_once_trusted()
    {
        var untrusted = Untrusted();
        _store.Servers.Enqueue(new FakeServer { Fail = untrusted });
        _store.Servers.Enqueue(new FakeServer());
        var connect = new ConnectViewModel(_session, _store) { ServerName = "deploy01" };

        await connect.ConnectCommand.ExecuteAsync();

        var question = Assert.Single(_ui.Questions);
        Assert.Contains("first time this console has connected to deploy01", question, StringComparison.Ordinal);
        Assert.Contains(untrusted.Fingerprint[..4] + " " + untrusted.Fingerprint[4..8], question, StringComparison.Ordinal);
        Assert.Contains("opendeploy-server certificate", question, StringComparison.Ordinal);
        Assert.Equal(untrusted.Fingerprint, _store.Opened[1].TrustedCertificate);
        Assert.Equal(new ConnectionSettings("deploy01", untrusted.Fingerprint), _store.Saved);
    }

    [Fact]
    public async Task Doesnt_connect_if_the_certificate_isnt_trusted()
    {
        _store.Servers.Enqueue(new FakeServer { Fail = Untrusted() });
        _ui.Answer = false;
        var closed = false;
        var connect = new ConnectViewModel(_session, _store) { ServerName = "deploy01" };
        connect.CloseRequested += (_, _) => closed = true;

        await connect.ConnectCommand.ExecuteAsync();

        Assert.False(closed);
        Assert.Contains("wasn't trusted", connect.ErrorText, StringComparison.Ordinal);
        Assert.Equal(new ConnectionSettings(), _store.Saved);
        Assert.Same(_local, _session.Server);
    }

    [Fact]
    public async Task Says_why_it_couldnt_connect()
    {
        _store.Servers.Enqueue(new FakeServer { Fail = new ServerUnavailableException("Can't reach the OpenDeploy Server at deploy02, port 8455.", new IOException()) });
        var connect = new ConnectViewModel(_session, _store) { ServerName = "deploy02" };
        await connect.ConnectCommand.ExecuteAsync();
        Assert.StartsWith("Can't reach the OpenDeploy Server at deploy02", connect.ErrorText, StringComparison.Ordinal);
        Assert.True(connect.HasError);

        connect.ServerName = "not a name";
        Assert.False(connect.HasError);                               // typing clears it
        await connect.ConnectCommand.ExecuteAsync();
        Assert.Contains("Enter the server's name", connect.ErrorText, StringComparison.Ordinal);
        Assert.Single(_store.Opened);                                 // a bad name isn't tried
    }

    [Fact]
    public async Task Can_switch_back_to_this_computer()
    {
        _store.HasLocalServer = true;
        _store.Saved = new ConnectionSettings("deploy01", "AB");
        var local = new FakeServer();
        _store.Servers.Enqueue(local);
        _ui.OnDialog = d =>
        {
            var connect = Assert.IsType<ConnectViewModel>(d);
            Assert.False(connect.UseThisComputer);
            Assert.Equal("deploy01", connect.ServerName);
            connect.UseThisComputer = true;
            connect.ConnectCommand.ExecuteAsync().GetAwaiter().GetResult();
            return false;
        };
        _session.UseRemembered("deploy01");
        Assert.Equal("deploy01", _session.ServerLabel);

        await _main.ChangeServerCommand.ExecuteAsync();

        Assert.Equal(new ConnectionSettings(), _store.Saved);
        Assert.Equal("This computer", _session.ServerLabel);
        Assert.Same(local, _session.Server);
    }

    [Fact]
    public async Task Says_where_to_go_when_this_computer_has_no_server()
    {
        _ui.OnDialog = _ => false;   // cancelled
        await _main.StartAsync();
        Assert.False(_session.IsConnected);
        Assert.Contains("Use Change server", _session.ConnectionError, StringComparison.Ordinal);
    }

    [Fact]
    public void Groups_fingerprints_for_reading() =>
        Assert.Equal("AB12 CD34 EF", Format.Fingerprint("AB12CD34EF"));
}
