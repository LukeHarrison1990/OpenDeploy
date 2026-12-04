using OpenDeploy.Client;
using OpenDeploy.Core.Library;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Server;

/// <summary>The package library, for the API. One import or update at a time, so downloads don't trip over each other.</summary>
public sealed class LibraryService(PackageRepository repository, HttpClient http) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PackageLibrary Library => new(repository, new WinGetClient(http));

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
        http.Dispose();
    }
}
