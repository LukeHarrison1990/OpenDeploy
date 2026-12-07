using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using OpenDeploy.Core.Common;

namespace OpenDeploy.Core.Library;

/// <summary>A package in WinGet's index: enough to find it, not to install it.</summary>
public sealed record WinGetIndexEntry(string Id, string Name, string? Moniker, string Version, IReadOnlyList<string> Tags);

/// <summary>
/// Every package in the WinGet community repository, read from the index WinGet itself searches:
/// a SQLite database (Public/index.db) inside source2.msix on Microsoft's WinGet CDN. Searching it
/// is local and instant, and it gives each package's latest version without asking GitHub.
/// </summary>
public sealed class WinGetIndex
{
    private readonly Dictionary<string, WinGetIndexEntry> _byId;
    private readonly HashSet<string> _popular;

    public WinGetIndex(IReadOnlyList<WinGetIndexEntry> entries, DateTimeOffset? published = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Entries = entries;
        Published = published;
        _byId = new Dictionary<string, WinGetIndexEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            _byId.TryAdd(e.Id, e);
        }
        _popular = new HashSet<string>(PopularPackages.All.Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<WinGetIndexEntry> Entries { get; }

    /// <summary>When Microsoft built this index, if it says.</summary>
    public DateTimeOffset? Published { get; }

    /// <summary>A package by its ID, ignoring case (WinGet's IDs are case-sensitive on GitHub, so this gives the right spelling).</summary>
    public WinGetIndexEntry? Find(string id) => _byId.GetValueOrDefault(id.Trim());

    /// <summary>
    /// Packages matching every word of the text, best first: an exact ID, name or short name
    /// (moniker) first, then names starting with the text, then other matches in names, IDs and
    /// tags. Popular packages come before others that match as well.
    /// </summary>
    public IReadOnlyList<WinGetIndexEntry> Search(string text, int max, out int total)
    {
        var query = (text ?? string.Empty).Trim();
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            total = 0;
            return [];
        }

        var scored = new List<(WinGetIndexEntry Entry, int Score)>();
        foreach (var e in Entries)
        {
            var score = 0;
            foreach (var w in words)
            {
                var s = WordScore(e, w);
                if (s == 0)
                {
                    score = 0;
                    break;
                }
                score += s;
            }
            if (score == 0)
            {
                continue;
            }
            if (e.Id.Equals(query, StringComparison.OrdinalIgnoreCase))
            {
                score += 1000;
            }
            else if (e.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
            {
                score += 500;
            }
            else if (e.Moniker is not null && e.Moniker.Equals(query, StringComparison.OrdinalIgnoreCase))
            {
                score += 400;
            }
            else if (e.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            {
                score += 100;
            }
            if (_popular.Contains(e.Id))
            {
                score += 40;
            }
            scored.Add((e, score));
        }
        total = scored.Count;
        return scored
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.Entry.Name.Length)
            .ThenBy(s => s.Entry.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Entry.Id, StringComparer.OrdinalIgnoreCase)
            .Take(max)
            .Select(s => s.Entry)
            .ToList();
    }

    private static int WordScore(WinGetIndexEntry e, string w)
    {
        const StringComparison Ci = StringComparison.OrdinalIgnoreCase;
        if (e.Name.StartsWith(w, Ci))
        {
            return 60;
        }
        if (e.Moniker is not null && e.Moniker.Equals(w, Ci))
        {
            return 55;
        }
        if (StartsAWord(e.Name, w))
        {
            return 50;
        }
        if (e.Id.Split('.').Any(part => part.StartsWith(w, Ci)))
        {
            return 45;
        }
        if (e.Moniker is not null && e.Moniker.StartsWith(w, Ci))
        {
            return 40;
        }
        if (e.Tags.Any(t => t.Equals(w, Ci)))
        {
            return 30;
        }
        if (e.Name.Contains(w, Ci))
        {
            return 20;
        }
        if (e.Id.Contains(w, Ci))
        {
            return 15;
        }
        return e.Tags.Any(t => t.StartsWith(w, Ci)) ? 10 : 0;
    }

    private static bool StartsAWord(string text, string word)
    {
        for (var i = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(word, i + 1, StringComparison.OrdinalIgnoreCase))
        {
            if (i == 0 || !char.IsLetterOrDigit(text[i - 1]))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Reads WinGet's index database (version 2 of its format).</summary>
    /// <exception cref="InvalidDataException">It isn't in a format this version of OpenDeploy can read.</exception>
    public static WinGetIndex FromDatabase(string path)
    {
        using var db = new WinSqlite(path, readOnly: true);
        if (!db.HasTable("packages"))
        {
            throw new InvalidDataException("WinGet's package index isn't in a format this version of OpenDeploy can read.");
        }

        var tags = new Dictionary<long, List<string>>();
        if (db.HasTable("tags2") && db.HasTable("tags2_map"))
        {
            foreach (var row in db.Query("SELECT m.package AS package, t.tag AS tag FROM tags2_map m JOIN tags2 t ON t.rowid = m.tag"))
            {
                if (row["package"] is long package && row["tag"] is string tag)
                {
                    if (!tags.TryGetValue(package, out var list))
                    {
                        tags[package] = list = [];
                    }
                    list.Add(tag);
                }
            }
        }

        var entries = new List<WinGetIndexEntry>();
        foreach (var row in db.Query("SELECT rowid AS rowid, id, name, moniker, latest_version FROM packages"))
        {
            if (row["id"] is string id && row["name"] is string name && row["latest_version"] is string version && id.Length > 0)
            {
                var rowid = row["rowid"] is long r ? r : -1;
                entries.Add(new WinGetIndexEntry(id, name, row["moniker"] as string, version, tags.TryGetValue(rowid, out var t) ? t : []));
            }
        }
        if (entries.Count == 0)
        {
            throw new InvalidDataException("WinGet's package index is empty, or isn't in a format this version of OpenDeploy can read.");
        }

        DateTimeOffset? published = null;
        if (db.HasTable("metadata"))
        {
            var written = db.Query("SELECT value FROM metadata WHERE name = 'lastwritetime'").Select(r => r["value"]).FirstOrDefault();
            if (long.TryParse(Convert.ToString(written, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
            {
                published = DateTimeOffset.FromUnixTimeSeconds(seconds);
            }
        }
        return new WinGetIndex(entries, published);
    }

    /// <summary>Takes the index database out of a downloaded source2.msix, into a file.</summary>
    public static void ExtractDatabase(Stream package, string destination)
    {
        using var zip = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        var entry = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals("Public/index.db", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("The WinGet package index download doesn't contain an index database.");
        entry.ExtractToFile(destination, overwrite: true);
    }
}

/// <summary>
/// Keeps a copy of WinGet's index in a folder and refreshes it once a day. A refresh that fails
/// keeps the copy there is, so searching carries on working with yesterday's index.
/// </summary>
public sealed class WinGetIndexStore : IDisposable
{
    /// <summary>The index WinGet itself uses for its "winget" source.</summary>
    public static readonly Uri DefaultSource = new("https://cdn.winget.microsoft.com/cache/source2.msix");

    /// <summary>How long a downloaded index is used before checking for a new one.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

    /// <summary>After a failed refresh, how long before trying again.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _folder;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly Uri _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WinGetIndex? _index;
    private IndexState? _state;
    private DateTimeOffset? _failedAt;

    public WinGetIndexStore(string folder, HttpClient http, TimeProvider? time = null, Uri? source = null)
    {
        _folder = folder;
        _http = http;
        _time = time ?? TimeProvider.System;
        _source = source ?? DefaultSource;
    }

    private string DatabasePath => Path.Combine(_folder, "winget-index.db");

    private string StatePath => Path.Combine(_folder, "winget-index.json");

    /// <summary>When the copy here was last checked against Microsoft's, if ever.</summary>
    public DateTimeOffset? Checked => _state?.Checked;

    /// <summary>The index, downloading or refreshing it first if it's due.</summary>
    /// <exception cref="HttpRequestException">It couldn't be downloaded, and there's no copy here.</exception>
    /// <exception cref="InvalidDataException">It isn't in a format this version of OpenDeploy can read, and there's no copy here.</exception>
    public async Task<WinGetIndex> GetAsync(bool refresh = false, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_index is null)
            {
                LoadSaved();
            }
            var now = _time.GetUtcNow();
            var due = refresh || _index is null || _state is null || now - _state.Checked >= MaxAge;
            var waiting = !refresh && _failedAt is { } failed && now - failed < RetryAfter;
            if (due && !(waiting && _index is not null))
            {
                try
                {
                    await RefreshAsync(ct).ConfigureAwait(false);
                    _failedAt = null;
                }
                catch (Exception ex) when (_index is not null && ex is HttpRequestException or IOException or InvalidDataException or InvalidOperationException or TaskCanceledException
                                           && !ct.IsCancellationRequested)
                {
                    // Keep using the copy we have; try again later.
                    _failedAt = now;
                }
            }
            return _index ?? throw new InvalidOperationException("WinGet's package index isn't available.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The index, or null if it can't be had (no network and no copy here). For lookups that have another way.</summary>
    public async Task<WinGetIndex?> TryGetAsync(CancellationToken ct = default)
    {
        try
        {
            return await GetAsync(false, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or InvalidOperationException or TaskCanceledException
                                   && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private void LoadSaved()
    {
        try
        {
            if (File.Exists(DatabasePath))
            {
                _index = WinGetIndex.FromDatabase(DatabasePath);
                _state = File.Exists(StatePath) ? JsonSerializer.Deserialize<IndexState>(File.ReadAllText(StatePath), Json) : null;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or JsonException or UnauthorizedAccessException or DllNotFoundException)
        {
            _index = null;
            _state = null;
        }
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _source);
        if (_index is not null && _state?.ETag is { Length: > 0 } etag && System.Net.Http.Headers.EntityTagHeaderValue.TryParse(etag, out var tag))
        {
            request.Headers.IfNoneMatch.Add(tag);
        }
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        if (response.StatusCode == HttpStatusCode.NotModified && _index is not null)
        {
            SaveState(_state! with { Checked = now });
            return;
        }
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Downloading WinGet's package index failed: {(int)response.StatusCode} ({response.ReasonPhrase}).", null, response.StatusCode);
        }

        Directory.CreateDirectory(_folder);
        var download = Path.Combine(_folder, "winget-index.msix.download");
        var extracted = DatabasePath + ".download";
        try
        {
            var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                var file = File.Create(download);
                await using (file.ConfigureAwait(false))
                {
                    await body.CopyToAsync(file, ct).ConfigureAwait(false);
                }
            }
            using (var package = File.OpenRead(download))
            {
                WinGetIndex.ExtractDatabase(package, extracted);
            }
            var index = WinGetIndex.FromDatabase(extracted); // also checks it can be read before replacing the old copy
            File.Move(extracted, DatabasePath, overwrite: true);
            _index = index;
            SaveState(new IndexState(now, response.Headers.ETag?.ToString()));
        }
        finally
        {
            TryDelete(download);
            TryDelete(extracted);
        }
    }

    private void SaveState(IndexState state)
    {
        _state = state;
        try
        {
            File.WriteAllText(StatePath, JsonSerializer.Serialize(state, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It's only used to avoid downloading again too soon.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for next time.
        }
    }

    public void Dispose() => _gate.Dispose();

    private sealed record IndexState(DateTimeOffset Checked, string? ETag);
}
