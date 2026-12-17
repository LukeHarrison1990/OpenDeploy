using OpenDeploy.Client;
using OpenDeploy.Core.Inventory;
using OpenDeploy.Protocol;

namespace OpenDeploy.Server;

/// <summary>The inventory's part of the API, under /api/inventory. See docs/inventory.md.</summary>
internal static class InventoryApi
{
    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api/inventory");

        api.MapGet("/status", (InventoryService inventory) => inventory.Status());

        api.MapGet("/computers", (string? collection, InventoryService inventory) =>
        {
            var subjects = inventory.Database.Subjects();
            if (!string.IsNullOrWhiteSpace(collection))
            {
                var members = inventory.ComputersIn([collection]).ToHashSet(StringComparer.OrdinalIgnoreCase);
                subjects = [.. subjects.Where(s => members.Contains(s.Computer.Name))];
            }
            var packages = inventory.VersionCheckedPackages();
            return subjects.Select(s => inventory.View(s.Computer,
                OutdatedSoftware.Find(s.Software, packages).Select(o => o.Package).Distinct(StringComparer.OrdinalIgnoreCase).Count()));
        });

        api.MapGet("/updates", (InventoryService inventory) => inventory.UpdatesNeeded());

        api.MapGet("/computers/{name}", (string name, InventoryService inventory) =>
        {
            var record = inventory.Database.Computer(name) ?? throw new KeyNotFoundException($"{name} isn't in the inventory.");
            var evaluator = inventory.Evaluator();
            var collections = new List<string>();
            foreach (var c in evaluator.Collections.Where(c => c.Kind != CollectionKinds.Folder && c.Id != BuiltInCollections.AllComputers))
            {
                try
                {
                    if (evaluator.Members(c.Id).Contains(record.Name))
                    {
                        collections.Add(c.Name);
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
                {
                    // A broken collection: shown with its problem in the list.
                }
            }
            var report = inventory.Database.Report(record.Name);
            var outdated = report is null ? [] : OutdatedSoftware.Find(
                report.Software.Select(s => new InstalledProgram(s.Name, s.Version, s.Publisher, s.User)), inventory.VersionCheckedPackages());
            return new ComputerDetailView(
                inventory.View(record, outdated.Select(o => o.Package).Distinct(StringComparer.OrdinalIgnoreCase).Count()),
                report,
                [.. inventory.Database.Changes(record.Name, null, 200).Select(Change)],
                [.. collections.Order(StringComparer.OrdinalIgnoreCase)],
                [.. outdated.Select(o => new OutdatedView(o.Program, o.Installed, o.User, o.Package, o.PackageVersion))]);
        });

        api.MapPost("/computers", (AddComputersRequest request, InventoryService inventory) =>
            inventory.Add(request.Computers, string.IsNullOrWhiteSpace(request.Source) ? "Added by hand" : request.Source.Trim(), request.Scan));

        api.MapPost("/computers/remove", (ComputersRequest request, InventoryService inventory) =>
            new { Removed = inventory.Remove(request.Computers) });

        api.MapPut("/computers/{name}/notes", (string name, NotesRequest request, InventoryService inventory) =>
        {
            inventory.Database.SetNotes(name, request.Notes);
            return Results.NoContent();
        });

        api.MapPost("/scan", (ComputersRequest request, InventoryService inventory) => inventory.Queue(request.Computers));

        api.MapPost("/wake", (ComputersRequest request, InventoryService inventory) => inventory.Wake(request.Computers));

        api.MapGet("/collections", (InventoryService inventory) =>
        {
            var evaluator = inventory.Evaluator();
            return evaluator.Collections.Select(c => View(evaluator, c)).ToList();
        });

        api.MapGet("/collections/{id}/members", (string id, InventoryService inventory) => inventory.ComputersIn([id]));

        api.MapPost("/collections/preview", (CollectionDefinition collection, InventoryService inventory) =>
        {
            var problems = CollectionValidator.Validate(collection).ToList();
            if (problems.Count > 0)
            {
                return new CollectionPreview([], problems);
            }
            try
            {
                if (string.IsNullOrEmpty(collection.Id))
                {
                    collection.Id = "preview";
                }
                var members = inventory.Evaluator([collection]).Members(collection.Id);
                return new CollectionPreview([.. members.Order(StringComparer.OrdinalIgnoreCase)], []);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
            {
                return new CollectionPreview([], [ex.Message]);
            }
        });

        api.MapPut("/collections", (CollectionDefinition collection, InventoryService inventory) =>
        {
            if (!string.IsNullOrEmpty(collection.Id) && BuiltInCollections.IsBuiltIn(collection.Id))
            {
                throw new InvalidOperationException($"'{collection.Name}' is made by OpenDeploy and can't be changed. Duplicate it to make your own.");
            }
            collection.Name = collection.Name?.Trim() ?? string.Empty;
            collection.BuiltIn = false;
            collection.Package = null;
            var problems = CollectionValidator.Validate(collection);
            if (problems.Count > 0)
            {
                throw new ArgumentException(string.Join(" ", problems));
            }
            if (string.IsNullOrEmpty(collection.Id))
            {
                collection.Id = Guid.NewGuid().ToString("N")[..12];
            }
            var current = inventory.Evaluator();
            if (collection.Parent is { } parent)
            {
                var folder = current.Find(parent);
                if (folder is null || folder.Kind != CollectionKinds.Folder)
                {
                    throw new ArgumentException($"'{parent}' isn't a folder.");
                }
                if (folder.BuiltIn)
                {
                    throw new ArgumentException($"'{folder.Name}' is one of OpenDeploy's folders. Put your collections at the top, or in a folder of your own.");
                }
                collection.Parent = folder.Id;
                for (var p = folder; p is not null; p = p.Parent is null ? null : current.Find(p.Parent))
                {
                    if (p.Id.Equals(collection.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ArgumentException("A folder can't go inside itself.");
                    }
                }
            }
            if (current.Collections.Any(c => !c.Id.Equals(collection.Id, StringComparison.OrdinalIgnoreCase) &&
                                             c.Name.Equals(collection.Name, StringComparison.OrdinalIgnoreCase) &&
                                             string.Equals(c.Parent, collection.Parent, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException($"There's already a collection called '{collection.Name}' here.");
            }
            collection.Computers = [.. collection.Computers.Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];

            // Work it out once before saving, so a rule that can't work (or loops) is refused now.
            var evaluator = inventory.Evaluator([collection]);
            _ = evaluator.Members(collection.Id);
            inventory.Database.SaveCollection(collection);
            return View(inventory.Evaluator(), collection);
        });

        api.MapDelete("/collections/{id}", (string id, InventoryService inventory) =>
        {
            if (BuiltInCollections.IsBuiltIn(id))
            {
                throw new InvalidOperationException("OpenDeploy's own collections can't be deleted.");
            }
            return inventory.Database.DeleteCollection(id) ? Results.NoContent() : throw new KeyNotFoundException($"There's no collection with the ID '{id}'.");
        });

        api.MapGet("/fields", () => InventoryFields.All.Select(f => new FieldView(f.Name, f.Label, f.Category, f.Type, f.Unit,
            [.. Operators.For(f.Type).Select(o => new OperatorView(o, Operators.Labels[o], !Operators.TakesNoValue(o)))])));

        api.MapGet("/software", (string? q, int? max, InventoryService inventory) =>
        {
            var packages = inventory.VersionCheckedPackages();
            // How many computers have each program older than its package's version.
            var outdated = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var subject in inventory.Database.Subjects())
            {
                foreach (var o in OutdatedSoftware.Find(subject.Software, packages))
                {
                    if (!outdated.TryGetValue(o.Program, out var set))
                    {
                        set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        outdated[o.Program] = set;
                    }
                    set.Add(subject.Computer.Name);
                }
            }
            return inventory.Database.Software(q, Math.Clamp(max ?? 2000, 1, 10000)).Select(s =>
            {
                var package = OutdatedSoftware.PackageFor(s.Name, packages);
                return new SoftwareView(s.Name, s.Publisher, s.Computers, s.Versions, package?.Package, package?.Version,
                    outdated.GetValueOrDefault(s.Name)?.Count ?? 0);
            });
        });

        api.MapGet("/software/installs", (string name, string? version, InventoryService inventory) =>
            inventory.Database.Installs(name, version).Select(i => new SoftwareInstallView(i.Computer, i.Name, i.Version, i.User)));

        api.MapGet("/changes", (string? computer, int? days, int? max, InventoryService inventory) =>
            inventory.Database.Changes(string.IsNullOrWhiteSpace(computer) ? null : computer,
                DateTimeOffset.UtcNow.AddDays(-Math.Clamp(days ?? 30, 1, 3650)), Math.Clamp(max ?? 1000, 1, 10000)).Select(Change));

        api.MapGet("/settings", (InventoryService inventory) => inventory.Settings);

        api.MapPut("/settings", (InventorySettings settings, InventoryService inventory) =>
        {
            inventory.SaveSettings(settings);
            return inventory.Settings;
        });

        api.MapPost("/sync", (InventoryService inventory) => inventory.SyncNow());
    }

    private static ChangeView Change(StoredChange c) => new(c.Computer, c.Time, c.Kind, c.Item, c.Detail);

    private static CollectionView View(CollectionEvaluator evaluator, CollectionDefinition c)
    {
        try
        {
            return new CollectionView(c, evaluator.Members(c.Id).Count, null);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            return new CollectionView(c, 0, ex.Message);
        }
    }
}
