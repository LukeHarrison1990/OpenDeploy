using OpenDeploy.Client;
using OpenDeploy.Core.Library;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Server;

/// <summary>
/// The package library, for the API. One import or update at a time, so downloads don't trip over
/// each other. Keeps a copy of WinGet's index in the cache folder, for searching all of WinGet.
/// </summary>
public sealed class LibraryService(PackageRepository repository, HttpClient http, string cacheFolder) : IDisposable
{
    private static readonly Dictionary<string, string> Categories =
        PopularPackages.All.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Category, StringComparer.OrdinalIgnoreCase);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly WinGetIndexStore _index = new(cacheFolder, http);

    private PackageLibrary Library => new(repository, new WinGetClient(http), null, _index);

    /// <summary>Packages in WinGet matching the text, best first.</summary>
    public async Task<LibrarySearchResult> SearchAsync(string? text, int max, CancellationToken ct)
    {
        WinGetIndex index;
        try
        {
            index = await _index.GetAsync(false, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or InvalidOperationException or TaskCanceledException or DllNotFoundException
                                   && !ct.IsCancellationRequested)
        {
            return new LibrarySearchResult([], 0, 0, null,
                $"WinGet's package index couldn't be downloaded ({ex.Message}) The server needs to reach cdn.winget.microsoft.com. You can still import a package by its WinGet ID.");
        }
        var found = index.Search(text ?? string.Empty, Math.Clamp(max, 1, 500), out var total);
        return new LibrarySearchResult(
            [.. found.Select(e => new LibraryItemView(e.Id, e.Name, e.Version, Categories.GetValueOrDefault(e.Id)))],
            total, index.Entries.Count, index.Published, null);
    }

    /// <summary>A package's details, and the installer importing it would use (or why it can't be deployed).</summary>
    public async Task<LibraryDetailsView> DetailsAsync(string id, string architecture, string preferType, CancellationToken ct)
    {
        var d = await Library.InspectAsync(id, new InstallerPreferences(architecture, preferType), ct).ConfigureAwait(false);
        return new LibraryDetailsView(d.Id, d.Name, d.Version, d.Publisher, d.Description, d.Installer, d.Problem);
    }

    public async Task<List<ImportResult>> ImportAsync(ImportRequest request, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var results = new List<ImportResult>();
            var options = new ImportOptions { Architecture = request.Architecture, PreferType = request.PreferType, Locale = request.Locale, VersionCheck = request.VersionCheck };
            foreach (var id in request.Ids)
            {
                try
                {
                    var p = await Library.ImportAsync(id, options, null, ct).ConfigureAwait(false);
                    results.Add(new ImportResult(id, true, p.Name, p.Definition.Version, null));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    results.Add(new ImportResult(id, false, null, null, ex.Message));
                }
            }
            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<List<UpdateView>> CheckAsync(CancellationToken ct)
    {
        var results = new List<UpdateView>();
        foreach (var p in repository.List().Where(p => p.Definition.IsFromLibrary))
        {
            try
            {
                var c = await Library.CheckAsync(p, ct).ConfigureAwait(false);
                results.Add(new UpdateView(c.Name, c.WinGetId, c.Current, c.Latest, c.UpdateAvailable, false, null));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                results.Add(new UpdateView(p.Name, p.Definition.WinGetId!, p.Definition.Version, "?", false, false, ex.Message));
            }
        }
        return results;
    }

    public async Task<List<UpdateView>> UpdateAsync(IReadOnlyList<string> names, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var results = new List<UpdateView>();
            foreach (var name in names)
            {
                try
                {
                    var package = repository.Get(name);
                    var c = await Library.UpdateAsync(package, false, null, ct).ConfigureAwait(false);
                    results.Add(new UpdateView(c.Name, c.WinGetId, c.Current, c.Latest, c.UpdateAvailable, c.UpdateAvailable, null));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    results.Add(new UpdateView(name, string.Empty, null, "?", false, false, ex.Message));
                }
            }
            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _gate.Dispose();
        _index.Dispose();
        http.Dispose();
    }
}
