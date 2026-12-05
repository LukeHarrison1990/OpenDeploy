using OpenDeploy.Core.Common;
using OpenDeploy.Core.Yaml;

namespace OpenDeploy.Core.Packages;

/// <summary>A saved set of packages that are deployed together, in order, e.g. "New starter PC".</summary>
public sealed class PackageGroup
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>Package names, in the order they run on each computer.</summary>
    public List<string> Packages { get; set; } = [];

    /// <summary>When a package fails on a computer, carry on with the next one (the default), or stop there.</summary>
    public bool ContinueAfterFailure { get; set; } = true;
}

public sealed class GroupNotFoundException(string name) : KeyNotFoundException($"There's no package group called '{name}'.");

/// <summary>
/// Package groups, one YAML file each in the Groups folder, e.g. Groups\New starter PC.yaml:
/// <code>
/// Name: New starter PC
/// Packages: [7-Zip, Google Chrome, Notepad++]
/// ContinueAfterFailure: true
/// </code>
/// </summary>
public sealed class GroupRepository(string root)
{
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
                // An unreadable file is left alone rather than hiding every other group.
            }
        }
        return [.. groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)];
    }

    public PackageGroup? Find(string name) =>
        List().FirstOrDefault(g => g.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    public PackageGroup Get(string name) => Find(name) ?? throw new GroupNotFoundException(name);

    /// <summary>Saves a group: new, changed, or renamed (pass its old name).</summary>
    public PackageGroup Save(PackageGroup group, string? oldName = null)
    {
        ArgumentNullException.ThrowIfNull(group);
        var name = group.Name.Trim();
        if (name.Length == 0)
        {
            throw new ArgumentException("The group needs a name.");
        }
        var packages = group.Packages.Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        if (packages.Count == 0)
        {
            throw new ArgumentException("Add at least one package to the group.");
        }
        var existing = Find(name);
        var renaming = oldName is not null && !oldName.Trim().Equals(name, StringComparison.OrdinalIgnoreCase);
        if (existing is not null && (oldName is null || renaming))
        {
            throw new ArgumentException($"There's already a group called '{existing.Name}'.");
        }
        if (oldName is not null)
        {
            _ = Get(oldName); // must exist
        }

        var saved = new PackageGroup
        {
            Name = name,
            Description = string.IsNullOrWhiteSpace(group.Description) ? null : group.Description.Trim(),
            Packages = packages,
            ContinueAfterFailure = group.ContinueAfterFailure,
        };
        Directory.CreateDirectory(Root);
        var file = FileFor(name);
        var temp = file + ".tmp";
        File.WriteAllText(temp, Serialize(saved));
        File.Move(temp, file, overwrite: true);
        if (renaming && !FileFor(oldName!).Equals(file, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(FileFor(oldName!));
        }
        return saved;
    }

    public void Delete(string name)
    {
        var group = Get(name);
        File.Delete(FileFor(group.Name));
    }

    /// <summary>What would stop the group deploying: missing packages, and each package's own problems.</summary>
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

    /// <summary>Finds the file by the group's name, wherever its file name came from.</summary>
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
        map["Packages"] = group.Packages.Cast<object?>().ToList();
        map["ContinueAfterFailure"] = new YamlPlain(group.ContinueAfterFailure ? "true" : "false");
        return YamlWriter.Write(map, "OpenDeploy package group: these packages run in this order on each computer.");
    }
}
