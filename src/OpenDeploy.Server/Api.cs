using OpenDeploy.Client;
using OpenDeploy.Core.Library;
using OpenDeploy.Core.Packages;
using OpenDeploy.Engine;

namespace OpenDeploy.Server;

/// <summary>The HTTP API, served on the local named pipe. See docs/server.md.</summary>
internal static class Api
{
    public static void Map(WebApplication app, RunnerFiles? runners, IDirectoryLookup? directory)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/status", (ServerSettings settings, DeploymentManager deployments) => new ServerStatus(
            ServerApp.Version, Environment.MachineName, $"{Environment.UserDomainName}\\{Environment.UserName}",
            settings.Paths.Root, deployments.RunningCount));

        api.MapGet("/packages", (PackageRepository repo) => repo.List().Select(p => new PackageSummary(
            p.Name, p.Definition.Version, p.Definition.Steps.Count, p.Definition.Source, p.Definition.WinGetId, p.Definition.Description, p.Directory,
            p.Definition.Updated)));

        api.MapGet("/packages/{name}", (string name, PackageRepository repo) => Detail(repo, repo.Get(name)));

        api.MapGet("/packages/{name}/problems", (string name, PackageRepository repo) =>
            new PackageValidator(repo).Validate(repo.Get(name)));

        api.MapPost("/targets/resolve", (TargetQuery query) => ResolveTargets(query, directory));

        api.MapPost("/deployments", (DeploymentRequest request, DeploymentManager deployments) =>
        {
            if (runners is null)
            {
                throw new InvalidOperationException("The runners (runners\\win-x64\\ODRunner.exe) aren't installed next to opendeploy-server.exe.");
            }
            var targets = ResolveTargets(request.Targets, directory);
            var options = new DeploymentOptions
            {
                ThrottleLimit = Math.Clamp(request.ThrottleLimit ?? 8, 1, 128),
                TimeoutMinutes = Math.Max(request.TimeoutMinutes ?? 0, 0),
                RebootTimeoutMinutes = Math.Clamp(request.RebootTimeoutMinutes ?? 20, 1, 240),
                KeepRemoteFiles = request.KeepRemoteFiles,
            };
            var started = deployments.Start(request.Package, targets, options);
            return Results.Accepted($"/api/deployments/{started.Id}", started);
        });

        api.MapGet("/deployments", (DeploymentManager deployments, int? last) => deployments.List(Math.Clamp(last ?? 50, 1, 1000)));

        api.MapGet("/deployments/{id}", (string id, DeploymentManager deployments) =>
            deployments.Get(id) ?? throw new KeyNotFoundException($"No deployment with ID '{id}'."));

        api.MapPost("/deployments/{id}/cancel", (string id, DeploymentManager deployments) =>
            deployments.Cancel(id) ? Results.NoContent() : throw new KeyNotFoundException($"No running deployment with ID '{id}'."));

        api.MapGet("/library/popular", () => PopularPackages.All.Select(p => new PopularView(p.Id, p.Name, p.Category)));

        api.MapPost("/library/import", (ImportRequest request, LibraryService library, CancellationToken ct) => library.ImportAsync(request, ct));

        api.MapGet("/library/updates", (LibraryService library, CancellationToken ct) => library.CheckAsync(ct));

        api.MapPost("/library/update", (List<string> names, LibraryService library, CancellationToken ct) => library.UpdateAsync(names, ct));
    }

    internal static IReadOnlyList<string> ResolveTargets(TargetQuery query, IDirectoryLookup? directory)
    {
        var names = new List<string>(query.Computers ?? []);
        if (query.ActiveDirectory is { } ad)
        {
            if (directory is null)
            {
                throw new PlatformNotSupportedException("Looking computers up in Active Directory needs the server to run on Windows.");
            }
            var q = new DirectoryQuery { SearchBase = ad.SearchBase, Group = ad.Group, Filter = ad.Filter, IncludeDisabled = ad.IncludeDisabled };
            if (!q.IsEmpty || ad.All)
            {
                names.AddRange(directory.FindComputers(q));
            }
        }
        return TargetList.Build(names);
    }

    private static PackageDetail Detail(PackageRepository repo, StoredPackage package)
    {
        var d = package.Definition;
        var files = Directory.Exists(package.FilesPath)
            ? Directory.EnumerateFiles(package.FilesPath, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(package.FilesPath, f))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];
        return new PackageDetail(
            package.Name, d.Version, d.Description, d.Publisher, d.Source, d.WinGetId, d.Updated,
            [.. d.Conditions.Select(PackageText.Condition)],
            [.. d.Steps.Select((s, i) => new StepDetail(i + 1, s.Name, s.Type, s.Enabled, PackageText.Step(s), [.. s.Conditions.Select(PackageText.Condition)]))],
            files,
            new PackageValidator(repo).Validate(package));
    }
}
