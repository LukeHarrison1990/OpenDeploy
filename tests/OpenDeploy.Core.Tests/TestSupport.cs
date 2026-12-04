using System.Net;
using System.Text;
using System.Text.Json;

namespace OpenDeploy.Core.Tests;

/// <summary>A temporary folder deleted at the end of each test.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

public static class Fixtures
{
    public static string Root => Path.Combine(AppContext.BaseDirectory, "Fixtures");

    public static string WinGetRoot => Path.Combine(Root, "winget");

    public static string Read(params string[] parts) => File.ReadAllText(Path.Combine([Root, .. parts]));

    /// <summary>The installer manifest of the only version kept for a fixture package.</summary>
    public static string InstallerManifest(string id)
    {
        var dir = Path.Combine(WinGetRoot, Library.WinGetClient.ManifestPath(id).Replace('/', Path.DirectorySeparatorChar));
        var versionDir = Directory.GetDirectories(dir).Single(d => char.IsDigit(Path.GetFileName(d)[0]));
        return File.ReadAllText(Path.Combine(versionDir, id + ".installer.yaml"));
    }
}

/// <summary>
/// Stands in for GitHub and vendor download sites: serves manifest files from a
/// folder laid out like the winget-pkgs repository, builds GitHub API folder
/// listings from it, and serves installer bytes registered by URL.
/// </summary>
public sealed class FakeWinGet : HttpMessageHandler
{
    private readonly string _root;
    private readonly Dictionary<string, byte[]> _downloads = new(StringComparer.Ordinal);

    public FakeWinGet(string root)
    {
        _root = root;
    }

    public List<Uri> Requests { get; } = [];

    public void AddDownload(string url, byte[] content) => _downloads[url] = content;

    /// <summary>Adds a minimal package whose installer is the given bytes.</summary>
    public void AddPackage(string id, string version, string installerType, byte[] installer, string? extraInstallerYaml = null)
    {
        var dir = Path.Combine(_root, Library.WinGetClient.ManifestPath(id).Replace('/', Path.DirectorySeparatorChar), version);
        Directory.CreateDirectory(dir);
        var ext = installerType is "msi" or "wix" ? "msi" : "exe";
        var url = $"https://downloads.example.com/{id}/{version}/setup-{version}.{ext}";
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(installer));
        File.WriteAllText(Path.Combine(dir, id + ".yaml"), $"PackageIdentifier: {id}\nPackageVersion: {version}\nDefaultLocale: en-US\nManifestType: version\n");
        File.WriteAllText(Path.Combine(dir, id + ".locale.en-US.yaml"),
            $"PackageIdentifier: {id}\nPackageVersion: {version}\nPackageLocale: en-US\nPublisher: Contoso\nPackageName: Contoso Tool\nShortDescription: A test tool.\n");
        File.WriteAllText(Path.Combine(dir, id + ".installer.yaml"),
            $"PackageIdentifier: {id}\nPackageVersion: {version}\nInstallerType: {installerType}\nScope: machine\n{extraInstallerYaml}" +
            $"Installers:\n- Architecture: x64\n  InstallerUrl: {url}\n  InstallerSha256: {hash}\nManifestType: installer\n");
        AddDownload(url, installer);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        Requests.Add(uri);
        var url = uri.ToString();
        if (_downloads.TryGetValue(url, out var bytes))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }

        const string api = "https://api.github.com/repos/microsoft/winget-pkgs/contents/";
        const string raw = "https://raw.githubusercontent.com/microsoft/winget-pkgs/master/";
        if (url.StartsWith(api, StringComparison.Ordinal))
        {
            var dir = Path.Combine(_root, Uri.UnescapeDataString(url[api.Length..]).Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(dir))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            var listing = Directory.GetDirectories(dir).Select(d => new { name = Path.GetFileName(d), type = "dir" });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(listing), Encoding.UTF8, "application/json"),
            });
        }
        if (url.StartsWith(raw, StringComparison.Ordinal))
        {
            var file = Path.Combine(_root, Uri.UnescapeDataString(url[raw.Length..]).Replace('/', Path.DirectorySeparatorChar));
            return Task.FromResult(File.Exists(file)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(File.ReadAllText(file)) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
