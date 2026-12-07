using System.Globalization;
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
        string fileName;
        try
        {
            progress?.Report($"Downloading {WinGetClient.FileNameFor(installer)}");
            fileName = await client.DownloadInstallerAsync(installer, files, null, ct).ConfigureAwait(false);
        }
        catch
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            throw;
        }

        var (conditions, step) = BuildManagedParts(meta, installer, fileName, options.VersionCheck);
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
            InstallerType = installer.InstallerType,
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
        var fileName = await client.DownloadInstallerAsync(installer, package.FilesPath, null, ct).ConfigureAwait(false);
        var (conditions, step) = BuildManagedParts(meta, installer, fileName, d.VersionCheck ?? true);

        // Swap managed items in place; keep the user's own.
        var oldFiles = d.Steps.Where(s => s.Managed && s.File is not null).Select(s => s.File!).ToList();
        var steps = d.Steps.Select(s => s.Managed ? step : s).ToList();
        if (!d.Steps.Any(s => s.Managed))
        {
            steps.Insert(0, step);
        }
        d.Steps = steps;
        d.Conditions = d.Conditions.Where(c => !c.Managed).Concat(conditions).ToList();
        d.Version = meta.Version;
        d.InstallerType = installer.InstallerType;
        d.Updated = Today();
        PackageRepository.Save(package.Directory, d, Header);

        foreach (var old in oldFiles.Where(f => !f.Equals(fileName, StringComparison.OrdinalIgnoreCase)))
        {
            var path = Path.Combine(package.FilesPath, old);
            if (File.Exists(path)) File.Delete(path);
        }
        return check;
    }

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
            var type = installer.InstallerType switch
            {
                "msi" or "wix" => "MSI",
                "burn" => "WiX bundle (EXE)",
                "inno" => "Inno Setup (EXE)",
                "nullsoft" => "NSIS (EXE)",
                "" => "EXE",
                var t => t.ToUpperInvariant(),
            };
            var arch = string.IsNullOrEmpty(installer.Architecture) || installer.Architecture == "neutral" ? "any architecture" : installer.Architecture;
            installerText = $"{type} for {arch}, installed silently for all users";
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
    public static (List<Condition> Conditions, PackageStep Step) BuildManagedParts(WinGetPackage meta, WinGetInstaller installer, string fileName, bool versionCheck)
    {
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
            var displayName = installer.DisplayName ?? meta.Name;
            var displayVersion = installer.DisplayVersion ?? meta.Version;
            conditions.Add(new Condition
            {
                Type = ConditionTypes.Application,
                Name = ApplicationPatterns(displayName),
                State = "NotInstalledOrOlder",
                Version = displayVersion,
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
