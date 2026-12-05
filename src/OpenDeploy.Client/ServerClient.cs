using System.IO.Pipes;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;

namespace OpenDeploy.Client;

/// <summary>
/// A client for the OpenDeploy Server's API. On Windows it connects to the local
/// named pipe \\.\pipe\OpenDeploy, which only administrators and the service account
/// can open. Elsewhere (development and tests) it uses a Unix domain socket.
/// </summary>
public sealed class ServerClient : IOpenDeployServer, IDisposable
{
    public const string DefaultPipeName = "OpenDeploy";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;

    public ServerClient(string endpoint = DefaultPipeName, TimeSpan? timeout = null)
    {
        var handler = new SocketsHttpHandler { ConnectCallback = (_, ct) => ConnectAsync(endpoint, ct) };
        _http = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://opendeploy/"),
            Timeout = timeout ?? TimeSpan.FromMinutes(30),
        };
    }

    /// <summary>True when <paramref name="endpoint"/> is a named pipe (Windows, no path separators) rather than a socket file path.</summary>
    public static bool IsPipeName(string endpoint) =>
        OperatingSystem.IsWindows() && endpoint.IndexOfAny(['/', '\\']) < 0;

    /// <summary>A pipe name on Windows; a socket file path otherwise.</summary>
    private static async ValueTask<Stream> ConnectAsync(string endpoint, CancellationToken ct)
    {
        if (IsPipeName(endpoint))
        {
            var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                return pipe;
            }
            catch (TimeoutException ex)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw new ServerUnavailableException(ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw new ServerUnavailableException("The OpenDeploy Server refused the connection. Only administrators on this computer can use it.", ex);
            }
        }
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint), ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (SocketException ex)
        {
            socket.Dispose();
            throw new ServerUnavailableException(ex);
        }
    }

    public Task<ServerStatus> GetStatusAsync(CancellationToken ct = default) => Get<ServerStatus>("api/status", ct);

    public Task<List<PackageSummary>> GetPackagesAsync(CancellationToken ct = default) => Get<List<PackageSummary>>("api/packages", ct);

    public Task<PackageDetail> GetPackageAsync(string name, CancellationToken ct = default) =>
        Get<PackageDetail>("api/packages/" + Uri.EscapeDataString(name), ct);

    public Task<List<GroupView>> GetGroupsAsync(CancellationToken ct = default) => Get<List<GroupView>>("api/groups", ct);

    public async Task<GroupView> SaveGroupAsync(GroupSave group, CancellationToken ct = default)
    {
        using var response = await Send(() => _http.PutAsJsonAsync("api/groups", group, Json, ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
        return (await response.Content.ReadFromJsonAsync<GroupView>(Json, ct).ConfigureAwait(false))!;
    }

    public async Task DeleteGroupAsync(string name, CancellationToken ct = default)
    {
        using var response = await Send(() => _http.DeleteAsync("api/groups/" + Uri.EscapeDataString(name), ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
    }

    public Task<List<string>> ValidatePackageAsync(string name, CancellationToken ct = default) =>
        Get<List<string>>($"api/packages/{Uri.EscapeDataString(name)}/problems", ct);

    public Task<List<string>> ResolveTargetsAsync(TargetQuery query, CancellationToken ct = default) =>
        Post<List<string>>("api/targets/resolve", query, ct);

    public Task<List<DirectoryItemView>> GetDirectoryChildrenAsync(string? parent, CancellationToken ct = default) =>
        Get<List<DirectoryItemView>>(parent is null ? "api/directory" : "api/directory?parent=" + Uri.EscapeDataString(parent), ct);

    public Task<List<DirectoryItemView>> SearchDirectoryAsync(string text, CancellationToken ct = default) =>
        Get<List<DirectoryItemView>>("api/directory/search?q=" + Uri.EscapeDataString(text), ct);

    public Task<List<string>> GetDirectoryComputersAsync(DirectoryComputersRequest request, CancellationToken ct = default) =>
        Post<List<string>>("api/directory/computers", request, ct);

    public Task<DeploymentStarted> StartDeploymentAsync(DeploymentRequest request, CancellationToken ct = default) =>
        Post<DeploymentStarted>("api/deployments", request, ct);

    public Task<List<DeploymentSummary>> GetDeploymentsAsync(int last = 50, CancellationToken ct = default) =>
        Get<List<DeploymentSummary>>($"api/deployments?last={last}", ct);

    public Task<DeploymentView> GetDeploymentAsync(string id, CancellationToken ct = default) =>
        Get<DeploymentView>($"api/deployments/{Uri.EscapeDataString(id)}", ct);

    public async Task CancelDeploymentAsync(string id, CancellationToken ct = default)
    {
        using var response = await Send(() => _http.PostAsync($"api/deployments/{Uri.EscapeDataString(id)}/cancel", null, ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
    }

    public Task<List<PopularView>> GetPopularAsync(CancellationToken ct = default) => Get<List<PopularView>>("api/library/popular", ct);

    public Task<List<ImportResult>> ImportAsync(ImportRequest request, CancellationToken ct = default) =>
        Post<List<ImportResult>>("api/library/import", request, ct);

    public Task<List<UpdateView>> CheckUpdatesAsync(CancellationToken ct = default) => Get<List<UpdateView>>("api/library/updates", ct);

    public Task<List<UpdateView>> UpdateAsync(IReadOnlyList<string> packageNames, CancellationToken ct = default) =>
        Post<List<UpdateView>>("api/library/update", packageNames, ct);

    private async Task<T> Get<T>(string path, CancellationToken ct)
    {
        using var response = await Send(() => _http.GetAsync(path, ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
        return (await response.Content.ReadFromJsonAsync<T>(Json, ct).ConfigureAwait(false))!;
    }

    private async Task<T> Post<T>(string path, object body, CancellationToken ct)
    {
        using var response = await Send(() => _http.PostAsJsonAsync(path, body, Json, ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
        return (await response.Content.ReadFromJsonAsync<T>(Json, ct).ConfigureAwait(false))!;
    }

    private static async Task<HttpResponseMessage> Send(Func<Task<HttpResponseMessage>> send)
    {
        try
        {
            return await send().ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.InnerException is ServerUnavailableException unavailable)
        {
            throw unavailable;
        }
    }

    private static async Task EnsureOk(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }
        string? message = null;
        try
        {
            message = (await response.Content.ReadFromJsonAsync<ErrorView>(Json, ct).ConfigureAwait(false))?.Error;
        }
        catch (JsonException)
        {
        }
        throw new ServerException(message ?? $"The server answered {(int)response.StatusCode} {response.ReasonPhrase}.", (int)response.StatusCode);
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>The server reported a problem with the request, e.g. an unknown package.</summary>
public sealed class ServerException(string message, int statusCode) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

/// <summary>The OpenDeploy Server isn't running, or can't be reached.</summary>
public sealed class ServerUnavailableException : Exception
{
    public ServerUnavailableException(Exception inner)
        : base("The OpenDeploy Server isn't running on this computer. Install it with 'opendeploy-server install', or start the OpenDeploy service.", inner)
    {
    }

    public ServerUnavailableException(string message, Exception inner) : base(message, inner)
    {
    }
}
