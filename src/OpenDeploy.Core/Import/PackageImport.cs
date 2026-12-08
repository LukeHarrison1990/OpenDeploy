using OpenDeploy.Core.Packages;

namespace OpenDeploy.Core.Import;

/// <summary>What to do when an imported package or group has the same name as one already here.</summary>
public enum IfExists
{
    /// <summary>Leave the one here alone and don't import it.</summary>
    Skip,

    /// <summary>Replace the one here (its files are kept).</summary>
    Replace,

    /// <summary>Import it under a new name, e.g. "7-Zip (2)".</summary>
    KeepBoth,
}

/// <summary>A package to import.</summary>
/// <param name="FilesFrom">A folder of the package's own files to copy in with it, or null.</param>
public sealed record ImportItem(PackageDefinition Definition, string? FilesFrom = null);

public sealed record ImportOptions
{
    public IfExists IfExists { get; init; } = IfExists.Skip;

    /// <summary>Copy installers that are used from where they are (e.g. on \\server\share) into the packages.</summary>
    public bool CopyOutsideFiles { get; init; }

    /// <summary>Only these packages (by name in the import); null for all.</summary>
    public IReadOnlyCollection<string>? Only { get; init; }
}

/// <param name="Imported">Each package imported: its name here.</param>
public sealed record ImportOutcome(List<string> Imported, List<string> Skipped, List<string> Groups, List<string> Problems);

/// <summary>Adds imported packages and groups, handling names that are already taken.</summary>
public static class PackageImport
{
    public static ImportOutcome Apply(PackageRepository packages, GroupRepository groups,
        IReadOnlyList<ImportItem> items, IReadOnlyList<PackageGroup> newGroups, ImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(newGroups);
        ArgumentNullException.ThrowIfNull(options);
        var outcome = new ImportOutcome([], [], [], []);
        var only = options.Only is null ? null : new HashSet<string>(options.Only, StringComparer.OrdinalIgnoreCase);
        var chosen = items.Where(i => only is null || only.Contains(i.Definition.Name)).ToList();

        // Work out every package's name here first, so steps that run another imported package follow a rename.
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var taken = new HashSet<string>(packages.List().Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var item in chosen)
        {
            var name = item.Definition.Name.Trim();
            if (names.ContainsKey(name))
            {
                outcome.Problems.Add($"'{name}' is in the import twice; the second was left out.");
                continue;
            }
            if (!taken.Contains(name) || options.IfExists == IfExists.Replace)
            {
                names[name] = name;
            }
            else if (options.IfExists == IfExists.KeepBoth)
            {
                names[name] = FreeName(name, taken);
            }
            else
            {
                outcome.Skipped.Add(name);
                names[name] = name;   // groups can still use the one already here
                continue;
            }
            taken.Add(names[name]);
        }

        foreach (var item in chosen)
        {
            var original = item.Definition.Name.Trim();
            if (outcome.Skipped.Contains(original, StringComparer.OrdinalIgnoreCase) || !names.TryGetValue(original, out var name))
            {
                continue;
            }
            try
            {
                var def = item.Definition;
                def.Name = name;
                foreach (var step in def.Steps.Where(s => s.Type == StepTypes.Nested && s.Package is not null))
                {
                    if (names.TryGetValue(step.Package!, out var renamed))
                    {
                        step.Package = renamed;
                    }
                }
                var existing = packages.Find(name);
                var stored = packages.SaveEdited(def, existing?.Name);
                if (item.FilesFrom is { } from && Directory.Exists(from))
                {
                    CopyFolder(from, stored.FilesPath);
                }
                if (options.CopyOutsideFiles)
                {
                    outcome.Problems.AddRange(OutsideFiles.CopyIn(stored).Select(p => $"{name}: {p}"));
                }
                outcome.Imported.Add(name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                outcome.Problems.Add($"{original}: {ex.Message}");
            }
        }

        var groupNames = new HashSet<string>(groups.List().Select(g => g.Name), StringComparer.OrdinalIgnoreCase);
        // Folders that end up with another name here, so the folders inside them still find them.
        var folderNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in newGroups)
        {
            var members = group.Packages
                .Where(p => names.ContainsKey(p) && (outcome.Imported.Contains(names[p], StringComparer.OrdinalIgnoreCase) || packages.Find(names[p]) is not null))
                .Select(p => names[p]).ToList();
            if (members.Count == 0 && group.Packages.Count > 0)
            {
                continue;   // none of its packages came in (a folder that only holds folders still does)
            }
            var parent = group.Parent is null ? null
                : folderNames.TryGetValue(group.Parent, out var renamed) ? renamed
                : groupNames.Contains(group.Parent) ? group.Parent : null;
            var name = group.Name.Trim();
            string? replacing = null;
            if (groupNames.Contains(name))
            {
                switch (options.IfExists)
                {
                    case IfExists.Skip:
                        outcome.Skipped.Add($"folder {name}");
                        folderNames[group.Name] = name;   // the one here stands in for it
                        continue;
                    case IfExists.Replace:
                        replacing = name;
                        break;
                    default:
                        name = FreeName(name, groupNames);
                        break;
                }
            }
            try
            {
                groups.Save(new PackageGroup
                {
                    Name = name,
                    Description = group.Description,
                    Parent = parent,
                    Packages = members,
                    ContinueAfterFailure = group.ContinueAfterFailure,
                }, replacing);
                groupNames.Add(name);
                folderNames[group.Name] = name;
                outcome.Groups.Add(name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                outcome.Problems.Add($"Folder {group.Name}: {ex.Message}");
            }
        }
        return outcome;
    }

    /// <summary>"Name (2)", "Name (3)"... whichever is free.</summary>
    public static string FreeName(string name, ISet<string> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        for (var n = 2; ; n++)
        {
            var candidate = $"{name} ({n})";
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    internal static void CopyFolder(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}

/// <summary>Installers and files a package uses from where they are (e.g. \\dc1\netlogon\app.msi).</summary>
public static class OutsideFiles
{
    /// <summary>The full paths a package's steps use from outside the package.</summary>
    public static IReadOnlyList<string> Of(PackageDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return [.. definition.Steps
            .SelectMany(s => new[] { s.Type == StepTypes.Install ? s.File : null, s.Type == StepTypes.FileCopy ? s.Source : null })
            .Where(PackageFilePaths.IsExternal)
            .Select(p => p!)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Paths the server can't see (as its own account).</summary>
    public static IReadOnlyList<string> Missing(PackageDefinition definition) =>
        [.. Of(definition).Where(p => !File.Exists(p) && !Directory.Exists(p))];

    /// <summary>
    /// Copies the package's outside files into its files folder and points the steps at the copies.
    /// Returns what couldn't be copied (those steps are left as they were).
    /// </summary>
    public static List<string> CopyIn(StoredPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var problems = new List<string>();
        var changed = false;
        foreach (var step in package.Definition.Steps)
        {
            try
            {
                if (step.Type == StepTypes.Install && PackageFilePaths.IsExternal(step.File))
                {
                    var name = Path.GetFileName(step.File!);
                    if (step.IncludeFolder)
                    {
                        PackageImport.CopyFolder(Path.GetDirectoryName(step.File!)!, package.FilesPath);
                        step.IncludeFolder = false;
                    }
                    else
                    {
                        CopyFile(step.File!, Path.Combine(package.FilesPath, name));
                    }
                    step.File = name;
                    changed = true;
                }
                else if (step.Type == StepTypes.FileCopy && PackageFilePaths.IsExternal(step.Source))
                {
                    var name = Path.GetFileName(step.Source!.TrimEnd('\\', '/'));
                    if (Directory.Exists(step.Source))
                    {
                        PackageImport.CopyFolder(step.Source, Path.Combine(package.FilesPath, name));
                    }
                    else
                    {
                        CopyFile(step.Source, Path.Combine(package.FilesPath, name));
                    }
                    step.Source = name;
                    changed = true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"couldn't copy {step.File ?? step.Source}: {ex.Message} It's still used from where it is.");
            }
        }
        if (changed)
        {
            PackageRepository.Save(package.Directory, package.Definition);
        }
        return problems;
    }

    private static void CopyFile(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to, overwrite: true);
    }
}
