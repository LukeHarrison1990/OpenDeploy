using Microsoft.AspNetCore.Builder;
using OpenDeploy.Engine.Tests;
using System.Net;
using System.Net.Sockets;
using OpenDeploy.Client;
using OpenDeploy.Core.Common;

namespace OpenDeploy.Server.Tests;

/// <summary>Consoles on other computers: HTTPS on a port, the server's own certificate, Windows sign-in.</summary>
public sealed class NetworkTests : IAsyncLifetime, IDisposable
{
    private readonly TempDir _dir = new();
    private readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _certificate = ServerCertificate.Create();
    private WebApplication? _app;
    private int _port;
    private string _pipe = string.Empty;

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public async Task InitializeAsync()
    {
        _port = FreePort();
        _pipe = OperatingSystem.IsWindows() ? $"OpenDeployTest-{Guid.NewGuid():N}" : _dir.Combine("od.sock");
        var settings = new ServerSettings { Paths = new OpenDeployPaths(_dir.Combine("data")), Endpoint = _pipe, NetworkPort = _port };
        _app = ServerApp.Build(settings, new ServerServices
        {
            Runners = new Engine.RunnerFiles("r.exe", "r.exe"),
            Certificate = _certificate,
        });
        await _app.StartAsync();
    }

    public async Task DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    public void Dispose()
    {
        _certificate.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public async Task Asks_before_trusting_the_servers_own_certificate()
    {
        using var client = new ServerClient($"https://localhost:{_port}");
        var ex = await Assert.ThrowsAsync<UntrustedCertificateException>(() => client.GetStatusAsync());
        Assert.Equal(ServerClient.Fingerprint(_certificate), ex.Fingerprint);
        Assert.Equal("localhost", ex.Server);
        Assert.Contains("OpenDeploy Server", ex.Subject, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Once_trusted_it_asks_for_a_Windows_sign_in()
    {
        using var client = new ServerClient($"https://localhost:{_port}", trustedCertificate: ServerClient.Fingerprint(_certificate));
        try
        {
            // On a Windows build machine the test's own account (an administrator) may sign in and get in.
            var status = await client.GetStatusAsync();
            Assert.True(OperatingSystem.IsWindows());
            Assert.False(string.IsNullOrEmpty(status.Version));
        }
        catch (ServerException ex)
        {
            Assert.Equal(401, ex.StatusCode);
            Assert.Contains("Windows sign-in", ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task This_computer_still_uses_the_pipe_without_signing_in()
    {
        using var client = new ServerClient(_pipe);
        Assert.False(string.IsNullOrEmpty((await client.GetStatusAsync()).Version));
    }

    [Fact]
    public async Task Says_plainly_when_nothing_is_listening()
    {
        using var client = new ServerClient($"https://localhost:{FreePort()}");
        var ex = await Assert.ThrowsAsync<ServerUnavailableException>(() => client.GetStatusAsync());
        Assert.Contains("Can't reach the OpenDeploy Server at localhost", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("deploy01", "https://deploy01:8455")]
    [InlineData(" deploy01.school.local ", "https://deploy01.school.local:8455")]
    [InlineData("10.0.0.5:9000", "https://10.0.0.5:9000")]
    [InlineData("https://deploy01:8455/", "https://deploy01:8455")]
    [InlineData("http://deploy01", "https://deploy01:8455")]
    public void Turns_a_typed_name_into_an_address(string typed, string address) =>
        Assert.Equal(address, ServerClient.AddressFor(typed));
}
