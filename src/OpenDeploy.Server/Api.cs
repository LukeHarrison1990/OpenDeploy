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

        api.MapGet("/packages/{name}/source", (string name, PackageRepository repo) =>
        {
            var p = repo.Get(name);
            return new PackageSource(p.Name, File.ReadAllText(p.File), [.. p.Files().Select(f => new PackageFileView(f.Path, f.Size))],
                new PackageValidator(repo).Validate(p));
        });

        api.MapPost("/packages/save", (PackageSaveRequest request, PackageRepository repo, GroupRepository groups) =>
        {
            var saved = repo.SaveEdited(PackageYaml.Parse(request.Yaml), request.OldName);
            if (request.OldName is { } old && !old.Equals(saved.Name, StringComparison.OrdinalIgnoreCase))
            {
                // The folder follows a renamed package.
                groups.RenamePackage(old, saved.Name);
            }
            return new PackageSaved(saved.Name, new PackageValidator(repo).Validate(saved));
        });

        api.MapPost("/packages/{name}/copy", (string name, PackageCopyRequest request, PackageRepository repo) =>
        {
            var copy = repo.Copy(name, request.NewName);
            return new PackageSaved(copy.Name, new PackageValidator(repo).Validate(copy));
        });

        api.MapDelete("/packages/{name}", (string name, PackageRepository repo, GroupRepository groups) =>
        {
            var deleted = repo.Get(name).Name;
            repo.Delete(deleted);
            groups.RemovePackage(deleted);
            return Results.NoContent();
        });

        // Installers can be large: no size limit, and streamed straight to disk.
        api.MapPut("/packages/{name}/files", async (string name, string path, HttpContext context, PackageRepository repo) =>
        {
            if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = null;
            }
            var file = await repo.Get(name).AddFileAsync(path, context.Request.Body, context.RequestAborted).ConfigureAwait(false);
            return new PackageFileView(file.Path, file.Size);
        });

        api.MapDelete("/packages/{name}/files", (string name, string path, PackageRepository repo) =>
        {
            repo.Get(name).DeleteFile(path);
            return Results.NoContent();
        });

        api.MapGet("/packages/{name}/problems", (string name, PackageRepository repo) =>
            new PackageValidator(repo).Validate(repo.Get(name)));

        api.MapPost("/targets/resolve", (TargetQuery query, InventoryService inventory) => ResolveTargets(query, directory, inventory));

        api.MapGet("/directory", (string? parent) => RequireDirectory(directory).Children(parent).Select(ItemView));

        api.MapGet("/directory/search", (string q) => RequireDirectory(directory).Search(q).Select(ItemView));

        api.MapPost("/directory/computers", (DirectoryComputersRequest request) =>
        {
            var lookup = RequireDirectory(directory);
            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in request.Items)
            {
                names.UnionWith(lookup.ComputersIn(item.DistinguishedName, item.Kind, request.IncludeDisabled));
            }
            return names.ToList();
        });

        api.MapGet("/groups", (GroupRepository groups, PackageRepository repo) => groups.List().Select(g => GroupView(g, repo)));

        api.MapGet("/groups/{name}", (string name, GroupRepository groups, PackageRepository repo) => GroupView(groups.Get(name), repo));

        api.MapPut("/groups", (GroupSave save, GroupRepository groups, PackageRepository repo) =>
        {
            var group = new PackageGroup
            {
                Name = save.Name,
                Description = save.Description,
                Parent = save.Parent,
                Packages = [.. save.Packages.Select(p => repo.Get(p).Name)], // each must exist; use its exact name
                ContinueAfterFailure = save.ContinueAfterFailure,
            };
            return GroupView(groups.Save(group, save.OldName), repo);
        });

        api.MapPost("/folders/move", (FolderMove move, GroupRepository groups, PackageRepository repo) =>
        {
            groups.Move([.. move.Packages.Select(p => repo.Get(p).Name)], move.Folders, move.Folder, move.Before);
            return Results.NoContent();
        });

        api.MapGet("/folders/notes", (ServerSettings settings) => FolderNotes.Read(settings.Paths));

        api.MapDelete("/folders/notes", (ServerSettings settings) =>
        {
            FolderNotes.Clear(settings.Paths);
            return Results.NoContent();
        });

        api.MapDelete("/groups/{name}", (string name, GroupRepository groups) =>
        {
            groups.Delete(name);
            return Results.NoContent();
        });

        api.MapPost("/deployments", (DeploymentRequest request, DeploymentManager deployments, GroupRepository groups, InventoryService inventory) =>
        {
            if (runners is null)
            {
                throw new InvalidOperationException("The runners (runners\\win-x64\\ODRunner.exe) aren't installed next to opendeploy-server.exe.");
            }
            var targets = ResolveTargets(request.Targets, directory, inventory);
            var options = new DeploymentOptions
            {
                ThrottleLimit = Math.Clamp(request.ThrottleLimit ?? 8, 1, 128),
                TimeoutMinutes = Math.Max(request.TimeoutMinutes ?? 0, 0),
                RebootTimeoutMinutes = Math.Clamp(request.RebootTimeoutMinutes ?? 20, 1, 240),
                KeepRemoteFiles = request.KeepRemoteFiles,
            };
            DeploymentStarted started;
            if (!string.IsNullOrWhiteSpace(request.Group))
            {
                var group = groups.Get(request.Group);
                var packages = groups.PackagesIn(group.Name);
                if (packages.Count == 0)
                {
                    throw new ArgumentException($"The folder '{group.Name}' has no packages in it.");
                }
                started = deployments.Start(packages, group.Name, group.ContinueAfterFailure, targets, options);
            }
            else if (request.Packages is { Count: > 0 } packages)
            {
                started = deployments.Start(packages, null, request.ContinueAfterFailure, targets, options);
            }
            else
            {
                started = deployments.Start(request.Package ?? throw new ArgumentException("Choose a package or folder to deploy."), targets, options);
            }
            return Results.Accepted($"/api/deployments/{started.Id}", started);
        });

        api.MapGet("/deployments", (DeploymentManager deployments, int? last) => deployments.List(Math.Clamp(last ?? 50, 1, 1000)));

        api.MapGet("/deployments/{id}", (string id, DeploymentManager deployments) =>
            deployments.Get(id) ?? throw new KeyNotFoundException($"No deployment with ID '{id}'."));

        api.MapPost("/deployments/{id}/cancel", (string id, DeploymentManager deployments) =>
            deployments.Cancel(id) ? Results.NoContent() : throw new KeyNotFoundException($"No running deployment with ID '{id}'."));

        api.MapPost("/import/pdq/preview", (PdqImportRequest request, PackageRepository repo, GroupRepository groups) =>
            PdqImportApi.Preview(request, repo, groups));

        api.MapPost("/import/pdq", (PdqImportRequest request, PackageRepository repo, GroupRepository groups) =>
            PdqImportApi.Import(request, repo, groups));

        api.MapPost("/export", (ExportRequest request, HttpContext context, PackageRepository repo, GroupRepository groups) =>
            ArchiveApi.Export(request, context, repo, groups));

        api.MapPut("/import/archive", (HttpContext context, ServerSettings settings, PackageRepository repo, GroupRepository groups) =>
            ArchiveApi.Upload(context, settings, repo, groups));

        api.MapPost("/import/archive", (ArchiveImportRequest request, ServerSettings settings, PackageRepository repo, GroupRepository groups) =>
            ArchiveApi.Import(request, settings, repo, groups));

        api.MapGet("/library/popular", () => PopularPackages.All.Select(p => new PopularView(p.Id, p.Name, p.Category)));

        api.MapGet("/library/search", (string? q, int? max, LibraryService library, CancellationToken ct) => library.SearchAsync(q, max ?? 200, ct));

        api.MapGet("/library/details", (string id, string? arch, string? prefer, LibraryService library, CancellationToken ct) =>
            library.DetailsAsync(id, arch ?? "x64", prefer ?? "msi", ct));

        api.MapPost("/library/import", (ImportRequest request, LibraryService library, CancellationToken ct) => library.ImportAsync(request, ct));

        api.MapGet("/library/updates", (LibraryService library, CancellationToken ct) => library.CheckAsync(ct));

        api.MapPost("/library/update", (List<string> names, LibraryService library, CancellationToken ct) => library.UpdateAsync(names, ct));
    }

    internal static IReadOnlyList<string> ResolveTargets(TargetQuery query, IDirectoryLookup? directory, InventoryService? inventory = null)
    {
        var names = new List<string>(query.Computers ?? []);
        if (query.Collections is { Count: > 0 } collections)
        {
            names.AddRange((inventory ?? throw new InvalidOperationException("The inventory isn't available.")).ComputersIn(collections));
        }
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

    private static GroupView GroupView(PackageGroup g, PackageRepository repo) =>
        new(g.Name, g.Description, g.Packages, g.ContinueAfterFailure, GroupRepository.Problems(g, repo), g.Parent);

    private static IDirectoryLookup RequireDirectory(IDirectoryLookup? directory) =>
        directory ?? throw new PlatformNotSupportedException("Browsing Active Directory needs the server to run on Windows.");

    private static DirectoryItemView ItemView(DirectoryItem i) => new(i.Name, i.DistinguishedName, i.Kind, i.DnsName, i.Disabled, i.HasChildren);
}
