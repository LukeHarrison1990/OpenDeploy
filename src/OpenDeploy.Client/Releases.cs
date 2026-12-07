using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpenDeploy.Client;

/// <summary>A file attached to a release, with the SHA-256 hash GitHub publishes for it (null if it doesn't).</summary>
public sealed record ReleaseAsset(string Name, Uri DownloadUrl, long Size, string? Sha256);

/// <summary>A published OpenDeploy release on GitHub.</summary>
/// <param name="Installer">The release's MSI, if it has one.</param>
public sealed record Release(Version Version, string Tag, string Name, string Notes, Uri Page, DateTimeOffset? Published, ReleaseAsset? Installer);

/// <summary>Turns version text such as "v0.2.0", "0.2.0" or "0.2.0+abc123" into a version (three parts).</summary>
public static class ReleaseVersion
{
    public static Version? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        var s = text.Trim().TrimStart('v', 'V');
        // Drop build metadata and pre-release labels: "0.2.0+abc" and "0.2.0-beta" are 0.2.0.
        var end = s.IndexOfAny(['+', '-', ' ']);
        if (end >= 0)
        {
            s = s[..end];
        }
        if (!Version.TryParse(s.Contains('.', StringComparison.Ordinal) ? s : s + ".0", out var v))
        {
            return null;
        }
        return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
    }

    /// <summary>"0.2.0", for messages.</summary>
    public static string Text(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return version.ToString(3);
    }
}

/// <summary>
/// Reads OpenDeploy's releases from GitHub and downloads their installers, checking each against
/// the SHA-256 hash GitHub publishes for it.
/// </summary>
public sealed class GitHubReleases(HttpClient http, string repository = GitHubReleases.Repository)
{
    public const string Repository = "LukeHarrison1990/OpenDeploy";

    /// <summary>The newest published release (pre-releases and drafts aren't included), or null if there isn't one.</summary>
    public async Task<Release?> GetLatestAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"https://api.github.com/repos/{repository}/releases/latest"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        AddUserAgent(request);
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            throw new HttpRequestException("GitHub is limiting how often this network can check. Try again in an hour.", null, response.StatusCode);
        }
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"GitHub answered {(int)response.StatusCode} ({response.ReasonPhrase}).", null, response.StatusCode);
        }
        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return Parse(json);
    }

    /// <summary>Reads a release from GitHub's JSON for it. Null if it has no usable version.</summary>
    public static Release? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (Bool(root, "draft") || Bool(root, "prerelease"))
        {
            return null;
        }
        var tag = Text(root, "tag_name");
        var version = ReleaseVersion.Parse(tag);
        if (tag is null || version is null || !Uri.TryCreate(Text(root, "html_url"), UriKind.Absolute, out var page))
        {
            return null;
        }
        DateTimeOffset? published = DateTimeOffset.TryParse(Text(root, "published_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var p) ? p : null;

        ReleaseAsset? installer = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                var name = Text(a, "name");
                if (name is null || !name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)
                    || !Uri.TryCreate(Text(a, "browser_download_url"), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
                {
                    continue;
                }
                var digest = Text(a, "digest");
                var sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToUpperInvariant() : null;
                var size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
                installer = new ReleaseAsset(name, url, size, sha);
                break;
            }
        }
        return new Release(version, tag, Text(root, "name") is { Length: > 0 } title ? title : tag, Text(root, "body") ?? string.Empty, page, published, installer);
    }

    /// <summary>
    /// Downloads an asset to a file, and keeps it only if its SHA-256 hash matches the one GitHub
    /// published. Refuses an asset GitHub has no hash for.
    /// </summary>
    /// <param name="progress">How far through, from 0 to 1.</param>
    public async Task DownloadAsync(ReleaseAsset asset, string path, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (asset.Sha256 is null)
        {
            throw new InvalidDataException($"GitHub hasn't published a checksum for {asset.Name}, so it can't be checked. Download it from the release page instead.");
        }

        var partial = path + ".download";
        using var request = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl);
        AddUserAgent(request);
        using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"Downloading {asset.Name} failed: GitHub answered {(int)response.StatusCode} ({response.ReasonPhrase}).", null, response.StatusCode);
            }
            var total = response.Content.Headers.ContentLength ?? asset.Size;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (source.ConfigureAwait(false))
            {
                var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await using (file.ConfigureAwait(false))
                {
                    var buffer = new byte[81920];
                    long done = 0;
                    int read;
                    while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        hash.AppendData(buffer, 0, read);
                        await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        done += read;
                        if (total > 0)
                        {
                            progress?.Report(Math.Min(1, (double)done / total));
                        }
                    }
                }
            }
            var actual = Convert.ToHexString(hash.GetHashAndReset());
            if (!actual.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(partial);
                throw new InvalidDataException($"The downloaded {asset.Name} doesn't match the checksum GitHub published for it, so it wasn't kept. Try again, or download it from the release page.");
            }
        }
        File.Move(partial, path, overwrite: true);
        progress?.Report(1);
    }

    private static void AddUserAgent(HttpRequestMessage request)
    {
        // GitHub's API refuses requests without one.
        var version = typeof(GitHubReleases).Assembly.GetName().Version;
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("OpenDeploy", version is null ? "0" : version.ToString(3)));
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
