using System.IO.Pipes;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace OpenDeploy.Client;

/// <summary>
/// A client for the OpenDeploy Server's API. On Windows it connects to the local
/// named pipe \\.\pipe\OpenDeploy, which only administrators and the service account
/// can open. Elsewhere (development and tests) it uses a Unix domain socket. For a
/// server on another computer, give its address (https://server:8455): the client
/// signs in as the current Windows user, and checks the server's certificate.
/// </summary>
public sealed class ServerClient : IOpenDeployServer, IDisposable
{
    public const string DefaultPipeName = "OpenDeploy";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;
    private readonly TimeSpan _timeout;
    private readonly Uri? _network;
    private readonly string? _trusted;
    private X509Certificate2? _untrusted;

    /// <param name="endpoint">A pipe name, a socket path, or https://server:port for a server on another computer.</param>
    /// <param name="timeout">For ordinary requests. Uploads, exports and imports of large installers have no time limit.</param>
    /// <param name="trustedCertificate">
    /// For a server on another computer: the SHA-256 fingerprint of its certificate, which the user has
    /// agreed to trust. Certificates Windows already trusts are accepted too.
    /// </param>
    public ServerClient(string endpoint = DefaultPipeName, TimeSpan? timeout = null, string? trustedCertificate = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        _timeout = timeout ?? TimeSpan.FromMinutes(30);
        if (IsNetworkAddress(endpoint))
        {
            _network = new Uri(endpoint.TrimEnd('/') + "/");
            _trusted = trustedCertificate;
            var handler = new SocketsHttpHandler
            {
                // Windows sign-in as the person running the console (Kerberos, or NTLM).
                Credentials = CredentialCache.DefaultNetworkCredentials,
                PreAuthenticate = true,
                SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = CheckCertificate },
            };
            _http = new HttpClient(handler) { BaseAddress = _network, Timeout = Timeout.InfiniteTimeSpan };
        }
        else
        {
            var handler = new SocketsHttpHandler { ConnectCallback = (_, ct) => ConnectAsync(endpoint, ct) };
            _http = new HttpClient(handler) { BaseAddress = new Uri("http://opendeploy/"), Timeout = Timeout.InfiniteTimeSpan };
        }
    }

    /// <summary>The network port consoles on other computers use, unless the server's set to another.</summary>
    public const int DefaultNetworkPort = 8455;

    /// <summary>True for https://… (a server on another computer).</summary>
    public static bool IsNetworkAddress(string endpoint) =>
        endpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>The address for a server name typed by a person: "deploy01", "deploy01.school.local:9000" or a full https:// address.</summary>
    public static string AddressFor(string server)
    {
        ArgumentNullException.ThrowIfNull(server);
        var s = server.Trim().TrimEnd('/');
        if (IsNetworkAddress(s))
        {
            return s;
        }
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            s = s[7..];
        }
        if (s.Length == 0 || s.Contains('/', StringComparison.Ordinal) || s.Contains(' ', StringComparison.Ordinal))
        {
            throw new ArgumentException("Enter the server's name or IP address, e.g. deploy01 or deploy01.school.local.");
        }
        var hasPort = s.StartsWith('[') ? s.Contains("]:", StringComparison.Ordinal) : s.Count(c => c == ':') == 1;
        return hasPort ? $"https://{s}" : $"https://{s}:{DefaultNetworkPort}";
    }

    /// <summary>The SHA-256 fingerprint of a certificate, as shown to people and stored by the console.</summary>
    public static string Fingerprint(X509Certificate certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
    }

    private bool CheckCertificate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null)
        {
            return false;
        }
        if (errors == SslPolicyErrors.None ||
            (_trusted is not null && Fingerprint(certificate).Equals(_trusted, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        // Remember it, so the console can show it and ask whether to trust it.
        _untrusted = new X509Certificate2(certificate);
        return false;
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

    public Task<PackageSource> GetPackageSourceAsync(string name, CancellationToken ct = default) =>
        Get<PackageSource>($"api/packages/{Uri.EscapeDataString(name)}/source", ct);

    public Task<PackageSaved> SavePackageAsync(PackageSaveRequest request, CancellationToken ct = default) =>
        Post<PackageSaved>("api/packages/save", request, ct);

    public Task<PackageSaved> CopyPackageAsync(string name, string newName, CancellationToken ct = default) =>
        Post<PackageSaved>($"api/packages/{Uri.EscapeDataString(name)}/copy", new PackageCopyRequest(newName), ct);

    public async Task DeletePackageAsync(string name, CancellationToken ct = default)
    {
        using var response = await Send(() => _http.DeleteAsync($"api/packages/{Uri.EscapeDataString(name)}", ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
    }

    /// <summary>Uploads a file into a package's files folder (replacing one of the same name).</summary>
    public async Task<PackageFileView> UploadPackageFileAsync(string name, string path, Stream content, CancellationToken ct = default)
    {
        using var body = new StreamContent(content, 1 << 16);
        using var response = await Send(() => _http.PutAsync($"api/packages/{Uri.EscapeDataString(name)}/files?path={Uri.EscapeDataString(path)}", body, ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
        return (await response.Content.ReadFromJsonAsync<PackageFileView>(Json, ct).ConfigureAwait(false))!;
    }

    public async Task DeletePackageFileAsync(string name, string path, CancellationToken ct = default)
    {
        using var response = await Send(() => _http.DeleteAsync($"api/packages/{Uri.EscapeDataString(name)}/files?path={Uri.EscapeDataString(path)}", ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
    }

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

    public async Task MoveToFolderAsync(FolderMove move, CancellationToken ct = default)
    {
        using var response = await Send(() => _http.PostAsJsonAsync("api/folders/move", move, Json, ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
    }

    public Task<List<string>> GetFolderNotesAsync(CancellationToken ct = default) => Get<List<string>>("api/folders/notes", ct);

    public async Task ClearFolderNotesAsync(CancellationToken ct = default)
    {
        using var response = await Send(() => _http.DeleteAsync("api/folders/notes", ct)).ConfigureAwait(false);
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

    public Task<LibrarySearchResult> SearchLibraryAsync(string text, int max = 200, CancellationToken ct = default) =>
        Get<LibrarySearchResult>($"api/library/search?q={Uri.EscapeDataString(text)}&max={max}", ct);

    public Task<LibraryDetailsView> GetLibraryDetailsAsync(string id, string architecture, string preferType, CancellationToken ct = default) =>
        Get<LibraryDetailsView>($"api/library/details?id={Uri.EscapeDataString(id)}&arch={Uri.EscapeDataString(architecture)}&prefer={Uri.EscapeDataString(preferType)}", ct);

    public Task<List<ImportResult>> ImportAsync(ImportRequest request, CancellationToken ct = default) =>
        Post<List<ImportResult>>("api/library/import", request, ct);

    public Task<List<UpdateView>> CheckUpdatesAsync(CancellationToken ct = default) => Get<List<UpdateView>>("api/library/updates", ct);

    public Task<List<UpdateView>> UpdateAsync(IReadOnlyList<string> packageNames, CancellationToken ct = default) =>
        Post<List<UpdateView>>("api/library/update", packageNames, ct);

    public Task<ImportPreview> PreviewPdqImportAsync(PdqImportRequest request, CancellationToken ct = default) =>
        Post<ImportPreview>("api/import/pdq/preview", request, ct);

    public Task<ImportSummary> ImportPdqAsync(PdqImportRequest request, CancellationToken ct = default) =>
        Post<ImportSummary>("api/import/pdq", request, ct);

    public async Task<List<string>> ExportAsync(ExportRequest request, Stream destination, CancellationToken ct = default)
    {
        using var response = await Send(() => _http.PostAsJsonAsync("api/export", request, Json, ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
        await response.Content.CopyToAsync(destination, ct).ConfigureAwait(false);
        var notes = response.Headers.TryGetValues(ExportNotesHeader, out var values) ? values.FirstOrDefault() : null;
        return notes is null ? [] : JsonSerializer.Deserialize<List<string>>(Convert.FromBase64String(notes), Json) ?? [];
    }

    /// <summary>Response header on an export: base64 JSON list of notes about anything left out.</summary>
    public const string ExportNotesHeader = "X-OpenDeploy-Notes";

    public async Task<ArchiveUploaded> UploadImportAsync(Stream archive, CancellationToken ct = default)
    {
        using var body = new StreamContent(archive);
        using var response = await Send(() => _http.PutAsync("api/import/archive", body, ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
        return (await response.Content.ReadFromJsonAsync<ArchiveUploaded>(Json, ct).ConfigureAwait(false))!;
    }

    public async Task<ImportSummary> ImportArchiveAsync(ArchiveImportRequest request, CancellationToken ct = default)
    {
        // Unpacking a large export takes a while: no time limit.
        using var response = await Send(() => _http.PostAsJsonAsync("api/import/archive", request, Json, ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
        return (await response.Content.ReadFromJsonAsync<ImportSummary>(Json, ct).ConfigureAwait(false))!;
    }

    // ---- Inventory ----

    private const string Inventory = "api/inventory/";

    public Task<InventoryStatus> GetInventoryStatusAsync(CancellationToken ct = default) => Get<InventoryStatus>(Inventory + "status", ct);

    public Task<List<ComputerView>> GetComputersAsync(string? collection = null, CancellationToken ct = default) =>
        Get<List<ComputerView>>(Inventory + "computers" + (collection is null ? string.Empty : "?collection=" + Uri.EscapeDataString(collection)), ct);

    public Task<ComputerDetailView> GetComputerAsync(string name, CancellationToken ct = default) =>
        Get<ComputerDetailView>(Inventory + "computers/" + Uri.EscapeDataString(name), ct);

    public Task<AddComputersResult> AddComputersAsync(AddComputersRequest request, CancellationToken ct = default) =>
        Post<AddComputersResult>(Inventory + "computers", request, ct);

    public async Task RemoveComputersAsync(IReadOnlyList<string> computers, CancellationToken ct = default) =>
        await Post<JsonElement>(Inventory + "computers/remove", new ComputersRequest(computers), ct).ConfigureAwait(false);

    public async Task SetComputerNotesAsync(string name, string? notes, CancellationToken ct = default)
    {
        using var response = await Send(() => _http.PutAsJsonAsync($"{Inventory}computers/{Uri.EscapeDataString(name)}/notes", new NotesRequest(notes), Json, ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
    }

    public Task<ScanQueued> ScanAsync(IReadOnlyList<string> computers, CancellationToken ct = default) =>
        Post<ScanQueued>(Inventory + "scan", new ComputersRequest(computers), ct);

    public Task<WakeResult> WakeAsync(IReadOnlyList<string> computers, CancellationToken ct = default) =>
        Post<WakeResult>(Inventory + "wake", new ComputersRequest(computers), ct);

    public Task<List<CollectionView>> GetCollectionsAsync(CancellationToken ct = default) => Get<List<CollectionView>>(Inventory + "collections", ct);

    public Task<List<string>> GetCollectionMembersAsync(string collection, CancellationToken ct = default) =>
        Get<List<string>>($"{Inventory}collections/{Uri.EscapeDataString(collection)}/members", ct);

    public Task<CollectionPreview> PreviewCollectionAsync(Protocol.CollectionDefinition collection, CancellationToken ct = default) =>
        Post<CollectionPreview>(Inventory + "collections/preview", collection, ct);

    public async Task<CollectionView> SaveCollectionAsync(Protocol.CollectionDefinition collection, CancellationToken ct = default)
    {
        using var response = await Send(() => _http.PutAsJsonAsync(Inventory + "collections", collection, Json, ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
        return (await response.Content.ReadFromJsonAsync<CollectionView>(Json, ct).ConfigureAwait(false))!;
    }

    public async Task DeleteCollectionAsync(string id, CancellationToken ct = default)
    {
        using var response = await Send(() => _http.DeleteAsync($"{Inventory}collections/{Uri.EscapeDataString(id)}", ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
    }

    public Task<List<FieldView>> GetInventoryFieldsAsync(CancellationToken ct = default) => Get<List<FieldView>>(Inventory + "fields", ct);

    public Task<List<SoftwareView>> GetSoftwareAsync(string? search = null, CancellationToken ct = default) =>
        Get<List<SoftwareView>>(Inventory + "software" + (string.IsNullOrWhiteSpace(search) ? string.Empty : "?q=" + Uri.EscapeDataString(search)), ct);

    public Task<List<SoftwareInstallView>> GetSoftwareInstallsAsync(string name, string? version = null, CancellationToken ct = default) =>
        Get<List<SoftwareInstallView>>($"{Inventory}software/installs?name={Uri.EscapeDataString(name)}" +
                                       (version is null ? string.Empty : "&version=" + Uri.EscapeDataString(version)), ct);

    public Task<List<ChangeView>> GetChangesAsync(string? computer = null, int days = 30, CancellationToken ct = default) =>
        Get<List<ChangeView>>($"{Inventory}changes?days={days}" + (computer is null ? string.Empty : "&computer=" + Uri.EscapeDataString(computer)), ct);

    public Task<Protocol.InventorySettings> GetInventorySettingsAsync(CancellationToken ct = default) => Get<Protocol.InventorySettings>(Inventory + "settings", ct);

    public async Task<Protocol.InventorySettings> SaveInventorySettingsAsync(Protocol.InventorySettings settings, CancellationToken ct = default)
    {
        using var response = await Send(() => _http.PutAsJsonAsync(Inventory + "settings", settings, Json, ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
        return (await response.Content.ReadFromJsonAsync<Protocol.InventorySettings>(Json, ct).ConfigureAwait(false))!;
    }

    public Task<SyncResult> SyncActiveDirectoryAsync(CancellationToken ct = default) => Post<SyncResult>(Inventory + "sync", new { }, ct);

    public Task<List<UpdateNeededView>> GetUpdatesNeededAsync(CancellationToken ct = default) => Get<List<UpdateNeededView>>(Inventory + "updates", ct);

    private async Task<T> Get<T>(string path, CancellationToken ct)
    {
        using var timeout = Timed(ct);
        ct = timeout.Token;
        using var response = await Send(() => _http.GetAsync(path, ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
        return (await response.Content.ReadFromJsonAsync<T>(Json, ct).ConfigureAwait(false))!;
    }

    private async Task<T> Post<T>(string path, object body, CancellationToken ct)
    {
        using var timeout = Timed(ct);
        ct = timeout.Token;
        using var response = await Send(() => _http.PostAsJsonAsync(path, body, Json, ct)).ConfigureAwait(false);
        await EnsureOk(response, ct).ConfigureAwait(false);
        return (await response.Content.ReadFromJsonAsync<T>(Json, ct).ConfigureAwait(false))!;
    }

    /// <summary>The usual time limit, for ordinary requests.</summary>
    private CancellationTokenSource Timed(CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_timeout);
        return cts;
    }

    private async Task<HttpResponseMessage> Send(Func<Task<HttpResponseMessage>> send)
    {
        HttpResponseMessage response;
        try
        {
            response = await send().ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.InnerException is ServerUnavailableException unavailable)
        {
            throw unavailable;
        }
        catch (HttpRequestException ex) when (_network is not null && _untrusted is { } certificate && ex.InnerException is AuthenticationException)
        {
            _untrusted = null;
            throw new UntrustedCertificateException(_network.Host, certificate, ex);
        }
        catch (HttpRequestException ex) when (_network is not null && ex.InnerException is SocketException or IOException or AuthenticationException)
        {
            throw new ServerUnavailableException(
                $"Can't reach the OpenDeploy Server at {_network.Host}, port {_network.Port}. Check the name, that the server is running, " +
                "that it allows consoles from other computers, and that the port is open in its firewall.", ex);
        }
        if (_network is not null && response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Dispose();
            throw new ServerException(
                $"{_network.Host} didn't accept your Windows sign-in. Sign in to this computer with a domain account that's allowed to use the server.", 401);
        }
        return response;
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

/// <summary>
/// A server on another computer presented a certificate Windows doesn't trust (usually its own
/// self-signed one). The console shows its fingerprint and asks whether to trust it.
/// </summary>
public sealed class UntrustedCertificateException(string server, X509Certificate2 certificate, Exception inner)
    : Exception($"The certificate of {server} isn't trusted yet.", inner)
{
    public string Server { get; } = server;

    public string Fingerprint { get; } = ServerClient.Fingerprint(certificate);

    public string Subject { get; } = certificate.Subject;

    public DateTime Expires { get; } = certificate.NotAfter;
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
