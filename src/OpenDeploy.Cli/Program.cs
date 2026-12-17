using System.Reflection;
using OpenDeploy.Cli;
using OpenDeploy.Core.Common;
using OpenDeploy.Core.Library;
using OpenDeploy.Core.Packages;

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

try
{
    var args0 = new CommandLine(args);
    return await Run(args0, cts.Token).ConfigureAwait(false);
}
catch (OpenDeploy.Client.ServerUnavailableException ex)
{
    Output.Error(ex.Message);
    return 1;
}
catch (UsageException ex)
{
    Output.Error(ex.Message);
    Console.Error.WriteLine("Run 'opendeploy help' for usage.");
    return 2;
}
catch (OperationCanceledException)
{
    Output.Error("Cancelled.");
    return 130;
}
#pragma warning disable CA1031 // Top-level handler: report any failure cleanly instead of a stack trace.
catch (Exception ex)
#pragma warning restore CA1031
{
    Output.Error(ex.Message);
    return 1;
}

static async Task<int> Run(CommandLine cl, CancellationToken ct)
{
    var paths = cl.Option("root") is { } root ? new OpenDeployPaths(root) : OpenDeployPaths.Default();
    var area = cl.Positional(0)?.ToLowerInvariant();
    var verb = cl.Positional(1)?.ToLowerInvariant();

    switch (area, verb)
    {
        case (null, _) or ("help", _) or ("-h", _) or ("--help", _) or ("/?", _):
            Output.Help();
            return 0;
        case ("version", _) or ("--version", _):
            Console.WriteLine($"OpenDeploy {typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev"}");
            return 0;

        case ("package", "list"):
            return PackageCommands.List(paths);
        case ("package", "show"):
            return PackageCommands.Show(paths, cl.Required(2, "package name"));
        case ("package", "new"):
            return PackageCommands.New(paths, cl.Required(2, "package name"), cl.Option("description"));
        case ("package", "validate"):
            return PackageCommands.Validate(paths, cl.Required(2, "package name"));

        case ("folder" or "group", "list"):
            return GroupCommands.List(paths);
        case ("folder" or "group", "show"):
            return GroupCommands.Show(paths, cl.Required(2, "folder name"));

        case ("deploy", _) when cl.Flag("server"):
            return await ServerCommands.Deploy(cl, ct).ConfigureAwait(false);
        case ("inventory", _):
            return await InventoryCommands.Run(verb, cl, ct).ConfigureAwait(false);
        case ("server", "status"):
            return await ServerCommands.Status(cl, ct).ConfigureAwait(false);
        case ("deploy", _):
            if (!OperatingSystem.IsWindows())
            {
                throw new UsageException("Deploying needs Windows: it uses the ADMIN$ share and the Service Control Manager.");
            }
            return await DeployCommands.Deploy(paths, cl, ct).ConfigureAwait(false);
        case ("targets", _):
            if (!OperatingSystem.IsWindows())
            {
                throw new UsageException("Looking up computers in Active Directory needs Windows.");
            }
            return DeployCommands.Targets(cl);
        case ("history", _):
            return DeployCommands.History(paths, cl);

        case ("library", "popular"):
            return LibraryCommands.Popular(cl.Positional(2));
        case ("library", "search"):
            return await LibraryCommands.Search(string.Join(' ', cl.PositionalsFrom(2)), ct).ConfigureAwait(false);
        case ("library", "import"):
            return await LibraryCommands.Import(paths, cl, ct).ConfigureAwait(false);
        case ("library", "check"):
            return await LibraryCommands.Check(paths, ct).ConfigureAwait(false);
        case ("library", "update"):
            return await LibraryCommands.Update(paths, cl, ct).ConfigureAwait(false);

        default:
            throw new UsageException($"Unknown command '{string.Join(' ', new[] { area, verb }.Where(s => s is not null))}'.");
    }
}

namespace OpenDeploy.Cli
{
    internal static class PackageCommands
    {
        public static int List(OpenDeployPaths paths)
        {
            var repo = new PackageRepository(paths);
            var packages = repo.List(out var broken);
            if (packages.Count == 0 && broken.Count == 0)
            {
                Console.WriteLine($"No packages yet in {repo.Root}.");
                Console.WriteLine("Import one with: opendeploy library import 7zip.7zip");
                return 0;
            }
            Output.Table(
                ["Name", "Version", "Steps", "Source"],
                packages.Select(p => new[]
                {
                    p.Name,
                    p.Definition.Version ?? string.Empty,
                    p.Definition.Steps.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    p.Definition.IsFromLibrary ? $"Library: {p.Definition.WinGetId}" : "Custom",
                }));
            foreach (var b in broken)
            {
                Output.Warning($"{Path.GetFileName(b.Directory)}: package.yaml couldn't be read ({b.Error})");
            }
            return 0;
        }

        public static int Show(OpenDeployPaths paths, string name)
        {
            var package = new PackageRepository(paths).Get(name);
            Console.Write(PackageYaml.Serialize(package.Definition, header: null));
            Console.WriteLine();
            Console.WriteLine($"# Folder: {package.Directory}");
            return 0;
        }

        public static int New(OpenDeployPaths paths, string name, string? description)
        {
            paths.EnsureCreated();
            var package = new PackageRepository(paths).Create(name, description);
            Console.WriteLine($"Created {package.File}");
            Console.WriteLine($"Put installers in {package.FilesPath}, then add steps to package.yaml.");
            return 0;
        }

        public static int Validate(OpenDeployPaths paths, string name)
        {
            var repo = new PackageRepository(paths);
            var package = repo.Get(name);
            var issues = new PackageValidator(repo).Validate(package);
            if (issues.Count == 0)
            {
                Output.Success($"'{package.Name}' is valid and ready to deploy.");
                return 0;
            }
            Output.Error($"'{package.Name}' has {issues.Count} problem(s):");
            foreach (var issue in issues)
            {
                Console.Error.WriteLine($"  - {issue}");
            }
            return 1;
        }
    }

    internal static class LibraryCommands
    {
        public static int Popular(string? filter)
        {
            var items = string.IsNullOrEmpty(filter) ? PopularPackages.All : PopularPackages.Search(filter).ToList();
            Output.Table(["WinGet ID", "Name", "Category"], items.Select(p => new[] { p.Id, p.Name, p.Category }));
            Console.WriteLine();
            Console.WriteLine("Import with: opendeploy library import <WinGet ID>");
            return 0;
        }

        /// <summary>WinGet's index, kept per user so it works without administrator rights.</summary>
        private static WinGetIndexStore IndexStore(HttpClient http) => new(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenDeploy", "WinGet"), http);

        public static async Task<int> Search(string query, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                throw new UsageException("Give some text to search for, e.g. opendeploy library search chrome");
            }
            using var http = WinGetClient.CreateHttpClient();
            using var store = IndexStore(http);
            WinGetIndex index;
            try
            {
                index = await store.GetAsync(false, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or InvalidOperationException or DllNotFoundException)
            {
                Output.Error($"WinGet's package index couldn't be downloaded: {ex.Message}");
                Console.WriteLine("It comes from cdn.winget.microsoft.com. You can still import a package by its WinGet ID.");
                return 1;
            }

            const int Shown = 30;
            var hits = index.Search(query, Shown, out var total);
            if (hits.Count == 0)
            {
                Console.WriteLine($"No WinGet package matches '{query}'.");
                return 0;
            }
            Output.Table(["WinGet ID", "Name", "Latest version"], hits.Select(e => new[] { e.Id, e.Name, e.Version }));
            Console.WriteLine();
            if (total > hits.Count)
            {
                Console.WriteLine($"The best {hits.Count} of {total} matches. Add words to narrow the search.");
            }
            Console.WriteLine("Import with: opendeploy library import <WinGet ID>");
            return 0;
        }

        public static async Task<int> Import(OpenDeployPaths paths, CommandLine cl, CancellationToken ct)
        {
            var ids = cl.PositionalsFrom(2);
            if (ids.Count == 0)
            {
                throw new UsageException("Give one or more WinGet package IDs, e.g. opendeploy library import Google.Chrome 7zip.7zip");
            }
            if (ids.Count > 1 && cl.Option("name") is not null)
            {
                throw new UsageException("--name can only be used when importing a single package.");
            }
            var options = new ImportOptions
            {
                Version = cl.Option("version"),
                Name = cl.Option("name"),
                Architecture = cl.Choice("arch", ["x64", "x86", "arm64"], "x64"),
                PreferType = cl.Choice("prefer", ["msi", "exe"], "msi"),
                Locale = cl.Option("locale") ?? "en-US",
                VersionCheck = !cl.Flag("no-version-check"),
                Force = cl.Flag("force"),
            };

            paths.EnsureCreated();
            using var http = WinGetClient.CreateHttpClient();
            using var store = IndexStore(http);
            var library = new PackageLibrary(new PackageRepository(paths), new WinGetClient(http), null, store);
            var progress = new Progress<string>(m => Console.WriteLine($"  {m}..."));
            var failed = 0;
            foreach (var id in ids)
            {
                try
                {
                    var package = await library.ImportAsync(id, options, progress, ct).ConfigureAwait(false);
                    var step = package.Definition.Steps[0];
                    Output.Success($"{package.Name} {package.Definition.Version} ({package.Definition.InstallerType}): {step.File} {step.Parameters}".TrimEnd());
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    Output.Error($"{id}: {ex.Message}");
                }
            }
            return failed == 0 ? 0 : 1;
        }

        public static async Task<int> Check(OpenDeployPaths paths, CancellationToken ct)
        {
            var repo = new PackageRepository(paths);
            var packages = repo.List().Where(p => p.Definition.IsFromLibrary).ToList();
            if (packages.Count == 0)
            {
                Console.WriteLine("No library packages yet.");
                return 0;
            }
            using var http = WinGetClient.CreateHttpClient();
            using var store = IndexStore(http);
            var library = new PackageLibrary(repo, new WinGetClient(http), null, store);
            var rows = new List<string[]>();
            foreach (var p in packages)
            {
                try
                {
                    var c = await library.CheckAsync(p, ct).ConfigureAwait(false);
                    rows.Add([c.Name, c.Current ?? "?", c.Latest, c.UpdateAvailable ? "Update available" : "Up to date"]);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    rows.Add([p.Name, p.Definition.Version ?? "?", "?", ex.Message]);
                }
            }
            Output.Table(["Package", "Yours", "Latest", "Status"], rows);
            return 0;
        }

        public static async Task<int> Update(OpenDeployPaths paths, CommandLine cl, CancellationToken ct)
        {
            var repo = new PackageRepository(paths);
            var names = cl.Flag("all")
                ? repo.List().Where(p => p.Definition.IsFromLibrary).Select(p => p.Name).ToList()
                : cl.PositionalsFrom(2);
            if (names.Count == 0)
            {
                throw new UsageException("Give the package names to update, or --all.");
            }
            using var http = WinGetClient.CreateHttpClient();
            using var store = IndexStore(http);
            var library = new PackageLibrary(repo, new WinGetClient(http), null, store);
            var progress = new Progress<string>(m => Console.WriteLine($"  {m}..."));
            var failed = 0;
            foreach (var name in names)
            {
                try
                {
                    var package = repo.Get(name);
                    var result = await library.UpdateAsync(package, cl.Flag("force"), progress, ct).ConfigureAwait(false);
                    if (result.UpdateAvailable || cl.Flag("force"))
                    {
                        Output.Success($"{result.Name}: {result.Current} -> {result.Latest}");
                    }
                    else
                    {
                        Console.WriteLine($"{result.Name}: already up to date ({result.Current}).");
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    Output.Error($"{name}: {ex.Message}");
                }
            }
            return failed == 0 ? 0 : 1;
        }
    }
}
