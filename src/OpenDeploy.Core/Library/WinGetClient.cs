using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using OpenDeploy.Core.Common;
using OpenDeploy.Core.Yaml;

namespace OpenDeploy.Core.Library;

public sealed class WinGetClientOptions
{
    public Uri RawBase { get; init; } = new("https://raw.githubusercontent.com/microsoft/winget-pkgs/master/");
    public Uri ApiBase { get; init; } = new("https://api.github.com/repos/microsoft/winget-pkgs/contents/");

    /// <summary>
    /// Optional GitHub token. Without one GitHub allows about 60 version lookups an
    /// hour, plenty for normal use. Defaults to the GITHUB_TOKEN environment variable.
    /// </summary>
    public string? GitHubToken { get; init; } = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
}

/// <summary>
/// Reads the WinGet community repository (github.com/microsoft/winget-pkgs, MIT
/// licence) and downloads installers, checking each one against its manifest's SHA256.
/// </summary>
public sealed class WinGetClient
{
    private readonly HttpClient _http;
    private readonly WinGetClientOptions _options;

    public WinGetClient(HttpClient http, WinGetClientOptions? options = null)
    {
        _http = http;
        _options = options ?? new WinGetClientOptions();
    }

    public static HttpClient CreateHttpClient()
    {
        var http = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromMinutes(30),
        };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("OpenDeploy", "0.1"));
        return http;
    }

    /// <summary>The manifest folder for a package ID, e.g. Google.Chrome -> manifests/g/Google/Chrome.</summary>
    public static string ManifestPath(string id)
    {
        var parts = id.Split('.');
        if (parts.Length < 2 || parts.Any(p => p.Length == 0 || p.Any(char.IsWhiteSpace)))
        {
            throw new ArgumentException($"'{id}' doesn't look like a WinGet package ID (for example Google.Chrome).", nameof(id));
        }
        return $"manifests/{char.ToLowerInvariant(id[0])}/{string.Join('/', parts)}";
    }

    /// <summary>Version folders for a package, newest first.</summary>
    public async Task<IReadOnlyList<string>> GetVersionsAsync(string id, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_options.ApiBase, ManifestPath(id)));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        if (!string.IsNullOrEmpty(_options.GitHubToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.GitHubToken);
        }
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new WinGetPackageNotFoundException(id);
        }
        ThrowIfRateLimited(response);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        return doc.RootElement.EnumerateArray()
            .Where(e => e.GetProperty("type").GetString() == "dir")
            .Select(e => e.GetProperty("name").GetString() ?? string.Empty)
            .Where(n => n.Length > 0 && char.IsDigit(n[0]))   // other folders are sub-packages, e.g. Google.Chrome.Beta
            .OrderByDescending(n => n, VersionComparer.Instance)
            .ToList();
    }

    /// <summary>Reads a package's manifests: the given version, or the newest one that has an installer manifest.</summary>
    public async Task<WinGetPackage> GetPackageAsync(string id, string? version = null, CancellationToken ct = default)
    {
        var basePath = ManifestPath(id);
        var candidates = version is not null ? [version] : (await GetVersionsAsync(id, ct).ConfigureAwait(false)).Take(5).ToList();
        if (candidates.Count == 0)
        {
            throw new WinGetPackageNotFoundException(id);
        }

        foreach (var v in candidates)
        {
            var installerYaml = await GetRawAsync($"{basePath}/{v}/{id}.installer.yaml", ct).ConfigureAwait(false);
            if (installerYaml is null)
            {
                continue;
            }
            var installer = YamlTree.LoadMap(installerYaml);

            YamlMap? locale = null;
            var versionYaml = await GetRawAsync($"{basePath}/{v}/{id}.yaml", ct).ConfigureAwait(false);
            if (versionYaml is not null)
            {
                var defaultLocale = YamlTree.LoadMap(versionYaml).GetString("DefaultLocale") ?? "en-US";
                var localeYaml = await GetRawAsync($"{basePath}/{v}/{id}.locale.{defaultLocale}.yaml", ct).ConfigureAwait(false);
                if (localeYaml is not null)
                {
                    locale = YamlTree.LoadMap(localeYaml);
                }
            }

            return new WinGetPackage(
                Id: id,
                Version: installer.GetString("PackageVersion") ?? v,
                Name: locale?.GetString("PackageName") ?? id,
                Publisher: locale?.GetString("Publisher"),
                Description: locale?.GetString("ShortDescription"),
                InstallerManifest: installer);
        }
        throw new WinGetPackageNotFoundException(id, version);
    }

    private async Task<string?> GetRawAsync(string path, CancellationToken ct)
    {
        using var response = await _http.GetAsync(new Uri(_options.RawBase, path), ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        ThrowIfRateLimited(response);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private static void ThrowIfRateLimited(HttpResponseMessage response)
    {
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            throw new HttpRequestException(
                $"GitHub refused the request (HTTP {(int)response.StatusCode}). Usually this is its limit of about 60 lookups " +
                "an hour without a token: set the GITHUB_TOKEN environment variable to a personal access token to raise it. " +
                "It can also mean a proxy or firewall is blocking api.github.com.",
                null, response.StatusCode);
        }
    }

    /// <summary>
    /// Downloads an installer into a folder and checks its SHA256 hash. Returns the file name.
    /// A file whose hash doesn't match the manifest is deleted and an error raised.
    /// </summary>
    public async Task<string> DownloadInstallerAsync(WinGetInstaller installer, string destination, IProgress<long>? progress = null, CancellationToken ct = default)
    {
        var url = installer.Url ?? throw new InvalidOperationException("The installer has no download address.");
        var fileName = FileNameFor(installer);
        Directory.CreateDirectory(destination);
        var path = Path.Combine(destination, fileName);
        var temp = path + ".download";

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var response = await _http.GetAsync(new Uri(url), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var output = File.Create(temp);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                total += read;
                progress?.Report(total);
            }
        }

        var actual = Convert.ToHexString(hash.GetHashAndReset());
        if (!string.IsNullOrEmpty(installer.Sha256) && !actual.Equals(installer.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(temp);
            throw new InvalidDataException($"The download of {fileName} didn't match its published SHA256 hash (expected {installer.Sha256}, got {actual}), so it was discarded.");
        }
        File.Move(temp, path, overwrite: true);
        return fileName;
    }

    /// <summary>A safe local file name for an installer, from its URL, with the right extension.</summary>
    public static string FileNameFor(WinGetInstaller installer)
    {
        var uri = new Uri(installer.Url ?? "https://localhost/installer");
        var name = FileNames.Safe(Uri.UnescapeDataString(uri.Segments[^1]).Trim('/'));
        var wanted = installer.IsZip ? ".zip" : installer.IsMsi ? ".msi" : ".exe";
        return Path.GetExtension(name).Equals(wanted, StringComparison.OrdinalIgnoreCase) ? name : name + wanted;
    }
}

public sealed class WinGetPackageNotFoundException(string id, string? version = null)
    : Exception(version is null
        ? $"WinGet package '{id}' wasn't found. IDs are case-sensitive, e.g. Google.Chrome."
        : $"WinGet package '{id}' version {version} wasn't found.");
