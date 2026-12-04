using OpenDeploy.Core.Common;

namespace OpenDeploy.Core.Packages;

/// <summary>A package on disk: its folder, its files folder and its definition.</summary>
public sealed record StoredPackage(string Directory, PackageDefinition Definition)
{
    public string File => Path.Combine(Directory, PackageRepository.PackageFileName);
    public string FilesPath => Path.Combine(Directory, PackageRepository.FilesFolderName);
    public string Name => string.IsNullOrEmpty(Definition.Name) ? Path.GetFileName(Directory) : Definition.Name;
}

/// <summary>A package folder whose package.yaml couldn't be read.</summary>
public sealed record BrokenPackage(string Directory, string Error);

/// <summary>
/// The packages folder: one sub-folder per package, holding package.yaml and a files folder.
/// </summary>
public sealed class PackageRepository
{
    public const string PackageFileName = "package.yaml";
    public const string FilesFolderName = "files";

    public PackageRepository(string packagesDirectory)
    {
        Root = packagesDirectory;
    }

    public PackageRepository(OpenDeployPaths paths) : this(paths.Packages) { }

    public string Root { get; }

    public IReadOnlyList<StoredPackage> List() => List(out _);

    public IReadOnlyList<StoredPackage> List(out IReadOnlyList<BrokenPackage> broken)
    {
        var packages = new List<StoredPackage>();
        var bad = new List<BrokenPackage>();
        if (Directory.Exists(Root))
        {
            foreach (var dir in Directory.EnumerateDirectories(Root))
            {
                var file = Path.Combine(dir, PackageFileName);
                if (!File.Exists(file))
                {
                    continue;
                }
                try
                {
                    packages.Add(new StoredPackage(dir, PackageYaml.Parse(File.ReadAllText(file))));
                }
                catch (Exception ex) when (ex is FormatException or IOException)
                {
                    bad.Add(new BrokenPackage(dir, ex.Message));
                }
            }
        }
        broken = bad;
        return packages.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Finds a package by folder path, by folder name, or by the Name inside package.yaml.
    /// </summary>
    public StoredPackage? Find(string nameOrPath)
    {
        if (Directory.Exists(nameOrPath) && File.Exists(Path.Combine(nameOrPath, PackageFileName)))
        {
            return Load(nameOrPath);
        }
        if (File.Exists(nameOrPath) && Path.GetFileName(nameOrPath).Equals(PackageFileName, StringComparison.OrdinalIgnoreCase))
        {
            return Load(Path.GetDirectoryName(Path.GetFullPath(nameOrPath))!);
        }
        var byFolder = Path.Combine(Root, FileNames.Safe(nameOrPath));
        if (File.Exists(Path.Combine(byFolder, PackageFileName)))
        {
            return Load(byFolder);
        }
        return List().FirstOrDefault(p => string.Equals(p.Definition.Name, nameOrPath, StringComparison.OrdinalIgnoreCase));
    }

    public StoredPackage Get(string nameOrPath) =>
        Find(nameOrPath) ?? throw new PackageNotFoundException(nameOrPath);

    public static StoredPackage Load(string directory)
    {
        var file = Path.Combine(directory, PackageFileName);
        return new StoredPackage(Path.GetFullPath(directory), PackageYaml.Parse(File.ReadAllText(file)));
    }

    public string FolderFor(string packageName) => Path.Combine(Root, FileNames.Safe(packageName));

    /// <summary>Creates a new, empty package. Fails if the folder already exists.</summary>
    public StoredPackage Create(string name, string? description = null)
    {
        var dir = FolderFor(name);
        if (Directory.Exists(dir))
        {
            throw new InvalidOperationException($"A package folder called '{Path.GetFileName(dir)}' already exists.");
        }
        var package = new PackageDefinition
        {
            Name = name,
            Version = "1.0",
            Description = description,
            Options = new PackageOptions { TimeoutMinutes = 120, StepTimeoutMinutes = 60 },
        };
        return Save(dir, package);
    }

    public static StoredPackage Save(string directory, PackageDefinition package, string? header = PackageYaml.DefaultHeader)
    {
        Directory.CreateDirectory(Path.Combine(directory, FilesFolderName));
        var file = Path.Combine(directory, PackageFileName);
        var temp = file + ".tmp";
        File.WriteAllText(temp, PackageYaml.Serialize(package, header));
        File.Move(temp, file, overwrite: true);
        return new StoredPackage(Path.GetFullPath(directory), package);
    }
}

public sealed class PackageNotFoundException(string package)
    : Exception($"Package '{package}' not found.")
{
    public string Package { get; } = package;
}
