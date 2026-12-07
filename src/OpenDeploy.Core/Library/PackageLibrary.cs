using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using OpenDeploy.Core.Common;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Core.Library;

public sealed record ImportOptions
{
    public string? Version { get; init; }
    public string? Name { get; init; }
    public string Architecture { get; init; } = "x64";
    public string PreferType { get; init; } = "msi";
    public string Locale { get; init; } = "en-US";

    /// <summary>Skip computers that already have this version or newer.</summary>
    public bool VersionCheck { get; init; } = true;

    /// <summary>Replace a package of the same name.</summary>
    public bool Force { get; init; }
}

public sealed record UpdateCheck(string Name, string WinGetId, string? Current, string Latest)
{
    public bool UpdateAvailable => VersionComparer.IsNewer(Latest, Current);
}

/// <summary>
/// Creates and updates packages from the WinGet community repository. Generated
/// steps and conditions are marked Managed, so updates replace only those and
/// keep anything people added themselves.
/// </summary>
/// <param name="index">
/// WinGet's index, if available: it gives each package's latest version and the exact spelling of
/// its ID without asking GitHub's API, which only allows about 60 requests an hour.
/// </param>
public sealed partial class PackageLibrary(PackageRepository repository, WinGetClient client, TimeProvider? time = null, WinGetIndexStore? index = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public const string Header =
        "OpenDeploy package generated from the WinGet community repository.\n" +
        "Items marked 'Managed: true' are replaced when the package is updated;\n" +
        "add your own steps and conditions freely.";

    public async Task<StoredPackage> ImportAsync(string id, ImportOptions options, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        (id, var meta) = await ReadPackageAsync(id, options.Version, progress, ct).ConfigureAwait(false);
        var prefs = new InstallerPreferences(options.Architecture, options.PreferType, options.Locale);
        var installer = InstallerSelector.Select(meta.InstallerManifest, prefs);

        var name = string.IsNullOrWhiteSpace(options.Name) ? meta.Name : options.Name!;
        var dir = repository.FolderFor(name);
        if (Directory.Exists(dir))
        {
            if (!options.Force)
            {
                throw new InvalidOperationException($"The package '{name}' already exists. Update it instead, or replace it with Force.");
            }
            Directory.Delete(dir, recursive: true);
        }

        var files = Path.Combine(dir, PackageRepository.FilesFolderName);
        (string File, IReadOnlyList<string> Programs) fetched;
        try
        {
            progress?.Report($"Downloading {WinGetClient.FileNameFor(installer)}");
            fetched = await FetchAsync(installer, files, ct).ConfigureAwait(false);
        }
        catch
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            throw;
        }

        var (conditions, step) = BuildManagedParts(meta, installer, fetched.File, options.VersionCheck, fetched.Programs);
        var package = new PackageDefinition
        {
            Name = name,
            Version = meta.Version,
            Description = meta.Description,
            Publisher = meta.Publisher,
            Source = "winget",
            WinGetId = id,
            Architecture = options.Architecture,
            PreferType = options.PreferType,
            Locale = options.Locale,
            VersionCheck = options.VersionCheck,
            InstallerType = TypeText(installer),
            Updated = Today(),
            Options = new PackageOptions { TimeoutMinutes = 60, StepTimeoutMinutes = 45 },
            Conditions = conditions,
            Steps = [step],
        };
        progress?.Report($"Imported {name} {meta.Version}");
        return PackageRepository.Save(dir, package, Header);
    }

    public async Task<UpdateCheck> CheckAsync(StoredPackage package, CancellationToken ct = default)
    {
        var id = package.Definition.WinGetId ?? throw new InvalidOperationException($"'{package.Name}' wasn't imported from the package library.");
        if (index is not null && (await index.TryGetAsync(ct).ConfigureAwait(false))?.Find(id) is { } entry)
        {
            return new UpdateCheck(package.Name, id, package.Definition.Version, entry.Version);
        }
        var versions = await client.GetVersionsAsync(id, ct).ConfigureAwait(false);
        var latest = versions.Count > 0 ? versions[0] : throw new WinGetPackageNotFoundException(id);
        return new UpdateCheck(package.Name, id, package.Definition.Version, latest);
    }

    /// <summary>Updates a library package to the newest WinGet version, if there is one (or always, with force).</summary>
    public async Task<UpdateCheck> UpdateAsync(StoredPackage package, bool force = false, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var d = package.Definition;
        var id = d.WinGetId ?? throw new InvalidOperationException($"'{package.Name}' wasn't imported from the package library.");
        (_, var meta) = await ReadPackageAsync(id, null, null, ct).ConfigureAwait(false);
        var check = new UpdateCheck(package.Name, id, d.Version, meta.Version);
        if (!check.UpdateAvailable && !force)
        {
            return check;
        }

        var prefs = new InstallerPreferences(d.Architecture ?? "x64", d.PreferType ?? "msi", d.Locale ?? "en-US");
        var installer = InstallerSelector.Select(meta.InstallerManifest, prefs);
        progress?.Report($"Downloading {package.Name} {meta.Version}");
        // What the old version left in the package's files: an installer, or a folder (from a ZIP, or a portable app).
        var oldEntries = d.Steps.Where(s => s.Managed).Select(ManagedEntry).OfType<string>().ToList();
        var (fileName, programs) = await FetchAsync(installer, package.FilesPath, ct).ConfigureAwait(false);
        var (conditions, step) = BuildManagedParts(meta, installer, fileName, d.VersionCheck ?? true, programs);
        var steps = d.Steps.Select(s => s.Managed ? step : s).ToList();
        if (!d.Steps.Any(s => s.Managed))
        {
            steps.Insert(0, step);
        }
        d.Steps = steps;
        d.Conditions = d.Conditions.Where(c => !c.Managed).Concat(conditions).ToList();
        d.Version = meta.Version;
        d.InstallerType = TypeText(installer);
        d.Updated = Today();
        PackageRepository.Save(package.Directory, d, Header);

        var kept = ManagedEntry(step);
        foreach (var old in oldEntries.Where(e => !e.Equals(kept, StringComparison.OrdinalIgnoreCase)))
        {
            var path = Path.Combine(package.FilesPath, old);
            if (File.Exists(path)) File.Delete(path);
            else if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        return check;
    }

    /// <summary>Where an installer inside a ZIP is unpacked to, in the package's files.</summary>
    public const string ZipFolder = "installer";

    /// <summary>
    /// Downloads the installer into the package's files, checking its hash, and unpacks a ZIP.
    /// Returns what the managed step uses (the installer's path within the files, or a portable
    /// app's folder) and, for a portable app, the programs in it to make shortcuts to.
    /// </summary>
    private async Task<(string File, IReadOnlyList<string> Programs)> FetchAsync(WinGetInstaller installer, string files, CancellationToken ct)
    {
        var downloaded = await client.DownloadInstallerAsync(installer, files, null, ct).ConfigureAwait(false);
        if (!installer.IsZip && !installer.IsPortable)
        {
            return (downloaded, []);
        }

        var download = Path.Combine(files, downloaded);
        var folder = installer.IsPortable ? PortableApp.Folder : ZipFolder;
        var target = Path.Combine(files, folder);
        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }
        if (installer.IsZip)
        {
            try
            {
                // Refuses entries that would land outside the folder.
                ZipFile.ExtractToDirectory(download, target);
            }
            finally
            {
                File.Delete(download);
            }
        }
        else
        {
            Directory.CreateDirectory(target);
            File.Move(download, Path.Combine(target, downloaded));
        }

        var inside = installer.IsZip
            ? installer.NestedFiles.Select(f => f.Replace('/', '\\').TrimStart('\\')).ToList()
            : [downloaded];
        var missing = inside.FirstOrDefault(f => !File.Exists(Path.Combine(target, f.Replace('\\', Path.DirectorySeparatorChar))));
        if (missing is not null)
        {
            throw new InvalidDataException($"The download doesn't contain {missing}, which its WinGet manifest says it does.");
        }
        return installer.IsPortable ? (folder, inside) : (folder + "\\" + inside[0], []);
    }

    /// <summary>The file or folder a managed step owns in the package's files, if any.</summary>
    private static string? ManagedEntry(PackageStep step) =>
        step.Type == StepTypes.Install && !string.IsNullOrEmpty(step.File) && !PackageFilePaths.IsExternal(step.File)
            ? step.File.Split('\\', '/')[0]
            : step.Type == StepTypes.PowerShell ? PortableApp.Folder : null;

    private static string TypeText(WinGetInstaller installer) =>
        installer.IsZip ? $"{installer.EffectiveType} (zip)" : installer.InstallerType;

    /// <summary>
    /// Reads a package's manifests. With the index, the latest version and the ID's exact spelling
    /// come from it, so nothing is asked of GitHub's API; without it (or if the index is a little
    /// behind GitHub), the version folders are listed through the API as before.
    /// </summary>
    private async Task<(string Id, WinGetPackage Package)> ReadPackageAsync(string id, string? version, IProgress<string>? progress, CancellationToken ct)
    {
        id = id.Trim();
        var entry = index is null ? null : (await index.TryGetAsync(ct).ConfigureAwait(false))?.Find(id);
        if (entry is not null)
        {
            id = entry.Id;
        }
        progress?.Report($"Reading the {id} manifest");
        if (entry is not null && version is null)
        {
            try
            {
                return (id, await client.GetPackageAsync(id, entry.Version, ct).ConfigureAwait(false));
            }
            catch (WinGetPackageNotFoundException)
            {
                // The index can be a few hours apart from GitHub: fall back to listing the versions.
            }
        }
        return (id, await client.GetPackageAsync(id, version, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// What importing a package would give, without downloading its installer: its details, and
    /// which installer would be used or why it can't be deployed.
    /// </summary>
    public async Task<WinGetDetails> InspectAsync(string id, InstallerPreferences preferences, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var (exactId, meta) = await ReadPackageAsync(id, null, null, ct).ConfigureAwait(false);
        string? installerText = null;
        string? problem = null;
        try
        {
            var installer = InstallerSelector.Select(meta.InstallerManifest, preferences);
            var type = installer.EffectiveType switch
            {
                "msi" or "wix" => "MSI",
                "burn" => "WiX bundle (EXE)",
                "inno" => "Inno Setup (EXE)",
                "nullsoft" => "NSIS (EXE)",
                "" => "EXE",
                var t => t.ToUpperInvariant(),
            };
            var arch = string.IsNullOrEmpty(installer.Architecture) || installer.Architecture == "neutral" ? "any architecture" : installer.Architecture;
            installerText = installer.IsPortable
                ? $"a portable app{(installer.IsZip ? " (ZIP)" : string.Empty)} for {arch}, copied to Program Files with a Start menu shortcut for everyone"
                : $"{type}{(installer.IsZip ? " inside a ZIP" : string.Empty)} for {arch}, installed silently for all users";
        }
        catch (NoSuitableInstallerException ex)
        {
            problem = ex.Message;
        }
        return new WinGetDetails(exactId, meta.Name, meta.Version, meta.Publisher, meta.Description, installerText, problem);
    }

    /// <summary>
    /// The generated part of a library package: an architecture check, a minimum
    /// Windows version if the manifest has one, a "skip if already up to date"
    /// check, and the silent install step.
    /// </summary>
    /// <param name="fileName">The installer, within the package's files; for a portable app, its folder.</param>
    /// <param name="portablePrograms">For a portable app: the programs in its folder to make shortcuts to.</param>
    public static (List<Condition> Conditions, PackageStep Step) BuildManagedParts(WinGetPackage meta, WinGetInstaller installer, string fileName, bool versionCheck,
        IReadOnlyList<string>? portablePrograms = null)
    {
        ArgumentNullException.ThrowIfNull(meta);
        ArgumentNullException.ThrowIfNull(installer);
        var conditions = new List<Condition>();
        if (installer.Architecture is "x64" or "arm64")
        {
            conditions.Add(new Condition { Type = ConditionTypes.Architecture, Value = [installer.Architecture], Managed = true });
        }
        if (installer.MinimumOSVersion is { } minOs && VersionComparer.IsNewer(minOs, "10.0.0.0"))
        {
            conditions.Add(new Condition { Type = ConditionTypes.OS, MinVersion = minOs, Managed = true });
        }
        if (versionCheck)
        {
            // A portable app is registered in Programs and Features under the package's own name and version.
            var displayName = installer.IsPortable ? meta.Name : installer.DisplayName ?? meta.Name;
            var displayVersion = installer.IsPortable ? meta.Version : installer.DisplayVersion ?? meta.Version;
            conditions.Add(new Condition
            {
                Type = ConditionTypes.Application,
                Name = ApplicationPatterns(displayName),
                State = "NotInstalledOrOlder",
                Version = displayVersion,
                Managed = true,
            });
        }

        if (installer.IsPortable)
        {
            var programs = portablePrograms is { Count: > 0 } p ? p
                : installer.NestedFiles.Count > 0 ? installer.NestedFiles
                : [WinGetClient.FileNameFor(installer)];
            return (conditions, new PackageStep
            {
                Name = $"Install {meta.Name} {meta.Version} (portable)",
                Type = StepTypes.PowerShell,
                Script = PortableApp.Script(meta.Id, meta.Name, meta.Version, meta.Publisher, programs),
                SuccessCodes = [0],
                Managed = true,
            });
        }

        var step = new PackageStep
        {
            Name = $"Install {meta.Name} {meta.Version}",
            Type = StepTypes.Install,
            File = fileName,
            Parameters = InstallerCommandLine.Arguments(installer),
            SuccessCodes = InstallerCommandLine.SuccessCodes(installer),
            Managed = true,
        };
        if (string.IsNullOrEmpty(step.Parameters))
        {
            step.Parameters = null;
        }
        return (conditions, step);
    }

    /// <summary>
    /// Programs and Features names to look for. Windows often registers more than
    /// the WinGet name ("Mozilla Firefox (x64 en-US)", "Python 3.13.17 (64-bit)"),
    /// so match the name exactly, followed by a space, or followed by a dot,
    /// which still stops "Git" matching "GitHub Desktop".
    /// </summary>
    public static List<string> ApplicationPatterns(string displayName)
    {
        var trimmed = LocaleSuffix().Replace(displayName, string.Empty);
        var b = Wildcard.Escape(trimmed);
        return [b, b + " *", b + ".*"];
    }

    [GeneratedRegex(@"\s*\([a-z]{2}(-[A-Za-z]{2,4})?\)$")]
    private static partial Regex LocaleSuffix();

    private string Today() => _time.GetLocalNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
