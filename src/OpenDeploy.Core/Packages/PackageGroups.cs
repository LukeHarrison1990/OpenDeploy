using OpenDeploy.Core.Common;
using OpenDeploy.Core.Yaml;

namespace OpenDeploy.Core.Packages;

/// <summary>
/// A folder of packages, e.g. "Browsers" or "New starter PC". Each package is in one folder at
/// most, and folders can hold other folders. Deploying a folder deploys everything in it, top to
/// bottom: its folders first (by name), then its own packages in their order.
/// </summary>
/// <remarks>Called a group in older versions, and still in the API and files, which haven't changed shape.</remarks>
public sealed class PackageGroup
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>The folder this one is in, or null at the top level.</summary>
    public string? Parent { get; set; }

    /// <summary>Package names, in the order they run on each computer.</summary>
    public List<string> Packages { get; set; } = [];

    /// <summary>When a package fails on a computer, carry on with the next one (the default), or stop there.</summary>
    public bool ContinueAfterFailure { get; set; } = true;
}

public sealed class GroupNotFoundException(string name) : KeyNotFoundException($"There's no folder called '{name}'.");

/// <summary>
/// Package folders, one YAML file each in the Groups folder, e.g. Groups\New starter PC.yaml:
/// <code>
/// Name: New starter PC
/// Parent: Staff
/// Packages: [7-Zip, Google Chrome, Notepad++]
/// ContinueAfterFailure: true
/// </code>
/// Names are unique across all folders. Changes that touch several files (moving packages,
/// renaming or deleting a folder) are made one at a time.
/// </summary>
public sealed class GroupRepository(string root)
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly object _changes = new();

    public string Root { get; } = root;

    public IReadOnlyList<PackageGroup> List()
    {
        if (!Directory.Exists(Root))
        {
            return [];
        }
        var groups = new List<PackageGroup>();
        foreach (var file in Directory.EnumerateFiles(Root, "*.yaml"))
        {
            try
            {
                groups.Add(Parse(File.ReadAllText(file), Path.GetFileNameWithoutExtension(file)));
            }
            catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
            {
                // An unreadable file is left alone rather than hiding every other folder.
            }
        }
        var ordered = groups.OrderBy(g => g.Name, Names).ToList();
        // A parent that's gone, or a loop (A in B in A), puts the folder at the top level.
        var byName = ordered.GroupBy(g => g.Name, Names).ToDictionary(g => g.Key, g => g.First(), Names);
        foreach (var g in ordered.Where(g => g.Parent is not null && (!byName.ContainsKey(g.Parent) || Loops(g, byName))))
        {
            g.Parent = null;
        }
        return ordered;
    }

    private static bool Loops(PackageGroup start, Dictionary<string, PackageGroup> byName)
    {
        var seen = new HashSet<string>(Names) { start.Name };
        for (var p = start.Parent; p is not null && byName.TryGetValue(p, out var parent); p = parent.Parent)
        {
            if (!seen.Add(parent.Name))
            {
                return true;
            }
        }
        return false;
    }

    public PackageGroup? Find(string name) =>
        List().FirstOrDefault(g => g.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    public PackageGroup Get(string name) => Find(name) ?? throw new GroupNotFoundException(name);

    /// <summary>The folder a package is in, or null at the top level.</summary>
    public PackageGroup? FolderOf(string package) =>
        List().FirstOrDefault(g => g.Packages.Contains(package.Trim(), Names));

    /// <summary>
    /// Everything deploying a folder deploys, in order: its folders first (by name, each in the
    /// same way), then its own packages.
    /// </summary>
    public List<string> PackagesIn(string name)
    {
        var all = List();
        var folder = all.FirstOrDefault(g => g.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) ?? throw new GroupNotFoundException(name);
        var result = new List<string>();
        void Add(PackageGroup f)
        {
            foreach (var child in all.Where(c => Names.Equals(c.Parent, f.Name)))
            {
                Add(child);
            }
            result.AddRange(f.Packages.Where(p => !result.Contains(p, Names)));
        }
        Add(folder);
        return result;
    }

    /// <summary>
    /// Saves a folder: new, changed, or renamed (pass its old name). Its packages are taken out
    /// of any other folder, since a package lives in one place. Folders inside a renamed one follow it.
    /// </summary>
    public PackageGroup Save(PackageGroup group, string? oldName = null)
    {
        ArgumentNullException.ThrowIfNull(group);
        lock (_changes)
        {
            var name = group.Name.Trim();
            if (name.Length == 0)
            {
                throw new ArgumentException("The folder needs a name.");
            }
            if (name.Contains('\\', StringComparison.Ordinal) || name.Contains('/', StringComparison.Ordinal))
            {
                throw new ArgumentException("A folder's name can't contain \\ or /.");
            }
            var all = List();
            var existing = all.FirstOrDefault(g => Names.Equals(g.Name, name));
            var renaming = oldName is not null && !Names.Equals(oldName.Trim(), name);
            if (existing is not null && (oldName is null || renaming))
            {
                throw new ArgumentException($"There's already a folder called '{existing.Name}'.");
            }
            var old = oldName is null ? null : all.FirstOrDefault(g => Names.Equals(g.Name, oldName.Trim())) ?? throw new GroupNotFoundException(oldName);

            var parent = string.IsNullOrWhiteSpace(group.Parent) ? null : group.Parent.Trim();
            if (parent is not null)
            {
                var p = all.FirstOrDefault(g => Names.Equals(g.Name, parent)) ?? throw new ArgumentException($"There's no folder called '{parent}' to put it in.");
                parent = p.Name;
                if (old is not null && (Names.Equals(parent, old.Name) || IsInside(all, parent, old.Name)))
                {
                    throw new ArgumentException("A folder can't go inside itself.");
                }
            }

            var saved = new PackageGroup
            {
                Name = name,
                Description = string.IsNullOrWhiteSpace(group.Description) ? null : group.Description.Trim(),
                Parent = parent,
                Packages = [.. group.Packages.Select(p => p.Trim()).Where(p => p.Length > 0).Distinct(Names)],
                ContinueAfterFailure = group.ContinueAfterFailure,
            };
            Write(saved, old?.Name);

            foreach (var other in all.Where(g => !Names.Equals(g.Name, old?.Name ?? name)))
            {
                var changed = false;
                if (other.Packages.RemoveAll(p => saved.Packages.Contains(p, Names)) > 0)
                {
                    changed = true;
                }
                if (renaming && Names.Equals(other.Parent, old!.Name))
                {
                    other.Parent = saved.Name;
                    changed = true;
                }
                if (changed)
                {
                    Write(other, other.Name);
                }
            }
            return saved;
        }
    }

    /// <summary>
    /// Deletes a folder. Nothing in it is deleted: its packages and folders move up into the
    /// folder it was in (or to the top level).
    /// </summary>
    public void Delete(string name)
    {
        lock (_changes)
        {
            var all = List();
            var group = all.FirstOrDefault(g => Names.Equals(g.Name, name.Trim())) ?? throw new GroupNotFoundException(name);
            var parent = group.Parent is null ? null : all.FirstOrDefault(g => Names.Equals(g.Name, group.Parent));
            if (parent is not null && group.Packages.Count > 0)
            {
                parent.Packages.AddRange(group.Packages.Where(p => !parent.Packages.Contains(p, Names)));
                Write(parent, parent.Name);
            }
            foreach (var child in all.Where(g => Names.Equals(g.Parent, group.Name)))
            {
                child.Parent = group.Parent;
                Write(child, child.Name);
            }
            File.Delete(FileFor(group.Name));
        }
    }

    /// <summary>
    /// Moves packages and folders into a folder (null: the top level). Packages go before
    /// <paramref name="before"/>, a package already in that folder, or at the end.
    /// </summary>
    public void Move(IReadOnlyCollection<string> packages, IReadOnlyCollection<string> folders, string? into, string? before = null)
    {
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(folders);
        lock (_changes)
        {
            var all = List();
            var target = string.IsNullOrWhiteSpace(into) ? null
                : all.FirstOrDefault(g => Names.Equals(g.Name, into.Trim())) ?? throw new GroupNotFoundException(into);
            foreach (var f in folders)
            {
                var folder = all.FirstOrDefault(g => Names.Equals(g.Name, f.Trim())) ?? throw new GroupNotFoundException(f);
                if (target is not null && (Names.Equals(target.Name, folder.Name) || IsInside(all, target.Name, folder.Name)))
                {
                    throw new ArgumentException($"The folder '{folder.Name}' can't go inside itself.");
                }
            }

            var moving = packages.Select(p => p.Trim()).Where(p => p.Length > 0).Distinct(Names).ToList();
            var changed = new HashSet<string>(Names);
            foreach (var g in all.Where(g => g.Packages.RemoveAll(p => moving.Contains(p, Names)) > 0))
            {
                changed.Add(g.Name);
            }
            if (target is not null && moving.Count > 0)
            {
                var at = before is null ? -1 : target.Packages.FindIndex(p => Names.Equals(p, before.Trim()));
                target.Packages.InsertRange(at < 0 ? target.Packages.Count : at, moving);
                changed.Add(target.Name);
            }
            foreach (var f in folders)
            {
                var folder = all.First(g => Names.Equals(g.Name, f.Trim()));
                folder.Parent = target?.Name;
                changed.Add(folder.Name);
            }
            foreach (var g in all.Where(g => changed.Contains(g.Name)))
            {
                Write(g, g.Name);
            }
        }
    }

    /// <summary>Takes a deleted package out of its folder.</summary>
    public void RemovePackage(string package) => Move([package], [], null);

    /// <summary>Points a folder at a package's new name.</summary>
    public void RenamePackage(string oldName, string newName)
    {
        lock (_changes)
        {
            foreach (var g in List().Where(g => g.Packages.Contains(oldName, Names)))
            {
                g.Packages = [.. g.Packages.Select(p => Names.Equals(p, oldName) ? newName : p)];
                Write(g, g.Name);
            }
        }
    }

    /// <summary>
    /// Groups from older versions could share a package; folders can't. Keeps each package in
    /// the first folder (by name) that has it and takes it out of the others. Returns what moved,
    /// as "Package: kept in A, taken out of B".
    /// </summary>
    public List<string> MakeFoldersExclusive()
    {
        lock (_changes)
        {
            var notes = new List<string>();
            var all = List();
            var home = new Dictionary<string, string>(Names);
            var changed = new HashSet<string>(Names);
            var takenOut = new Dictionary<string, List<string>>(Names);
            foreach (var g in all)
            {
                foreach (var p in g.Packages.ToList())
                {
                    if (home.TryAdd(p, g.Name))
                    {
                        continue;
                    }
                    g.Packages.RemoveAll(x => Names.Equals(x, p));
                    changed.Add(g.Name);
                    if (!takenOut.TryGetValue(p, out var list))
                    {
                        takenOut[p] = list = [];
                    }
                    list.Add(g.Name);
                }
            }
            foreach (var g in all.Where(g => changed.Contains(g.Name)))
            {
                Write(g, g.Name);
            }
            foreach (var (package, folders) in takenOut.OrderBy(t => t.Key, Names))
            {
                notes.Add($"{package}: kept in {home[package]}, taken out of {string.Join(", ", folders)}");
            }
            return notes;
        }
    }

    private static bool IsInside(IReadOnlyList<PackageGroup> all, string folder, string ancestor)
    {
        var seen = new HashSet<string>(Names);
        for (var f = all.FirstOrDefault(g => Names.Equals(g.Name, folder)); f?.Parent is not null && seen.Add(f.Name); f = all.FirstOrDefault(g => Names.Equals(g.Name, f.Parent)))
        {
            if (Names.Equals(f.Parent, ancestor))
            {
                return true;
            }
        }
        return false;
    }

    private void Write(PackageGroup group, string? oldName)
    {
        Directory.CreateDirectory(Root);
        var oldFile = oldName is null ? null : FileFor(oldName);
        var file = oldFile is not null && Names.Equals(oldName, group.Name) ? oldFile : Path.Combine(Root, FileNames.Safe(group.Name) + ".yaml");
        var temp = file + ".tmp";
        File.WriteAllText(temp, Serialize(group));
        File.Move(temp, file, overwrite: true);
        if (oldFile is not null && !oldFile.Equals(file, StringComparison.OrdinalIgnoreCase) && File.Exists(oldFile))
        {
            File.Delete(oldFile);
        }
    }

    /// <summary>What would stop the folder deploying: missing packages, and each package's own problems.</summary>
    public static List<string> Problems(PackageGroup group, PackageRepository packages)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(packages);
        var problems = new List<string>();
        var validator = new PackageValidator(packages);
        foreach (var name in group.Packages)
        {
            var package = packages.Find(name);
            if (package is null)
            {
                problems.Add($"The package '{name}' no longer exists.");
                continue;
            }
            problems.AddRange(validator.Validate(package).Select(p => $"{package.Name}: {p}"));
        }
        return problems;
    }

    /// <summary>Finds the file by the folder's name, wherever its file name came from.</summary>
    private string FileFor(string name)
    {
        if (Directory.Exists(Root))
        {
            foreach (var file in Directory.EnumerateFiles(Root, "*.yaml"))
            {
                try
                {
                    if (Parse(File.ReadAllText(file), Path.GetFileNameWithoutExtension(file)).Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        return file;
                    }
                }
                catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
                {
                    // Not this one.
                }
            }
        }
        return Path.Combine(Root, FileNames.Safe(name.Trim()) + ".yaml");
    }

    public static PackageGroup Parse(string yaml, string fallbackName)
    {
        var m = YamlTree.LoadMap(yaml);
        return new PackageGroup
        {
            Name = m.GetString("Name") is { Length: > 0 } n ? n : fallbackName,
            Description = m.GetString("Description"),
            Parent = m.GetString("Parent") is { Length: > 0 } parent ? parent : null,
            Packages = m.GetStringList("Packages"),
            ContinueAfterFailure = m.GetBool("ContinueAfterFailure") ?? true,
        };
    }

    public static string Serialize(PackageGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        var map = new YamlMap { ["Name"] = group.Name };
        if (group.Description is not null)
        {
            map["Description"] = group.Description;
        }
        if (group.Parent is not null)
        {
            map["Parent"] = group.Parent;
        }
        map["Packages"] = group.Packages.Cast<object?>().ToList();
        map["ContinueAfterFailure"] = new YamlPlain(group.ContinueAfterFailure ? "true" : "false");
        return YamlWriter.Write(map, "OpenDeploy package folder: deploying it runs its folders, then these packages, in this order, on each computer.");
    }
}
