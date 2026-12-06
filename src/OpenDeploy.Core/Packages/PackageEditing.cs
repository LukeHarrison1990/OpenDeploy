using OpenDeploy.Core.Common;

namespace OpenDeploy.Core.Packages;

/// <summary>A file in a package's files folder.</summary>
/// <param name="Path">Relative to the files folder, with \ or / as on this system.</param>
public sealed record PackageFile(string Path, long Size);

/// <summary>Making, changing, copying and deleting packages and their files (used by the package editor).</summary>
public static class PackageEditing
{
    /// <summary>
    /// Saves a package from the editor: a new one (no old name), a changed one, or a renamed one,
    /// whose folder moves to match its new name. Files go with it.
    /// </summary>
    public static StoredPackage SaveEdited(this PackageRepository repo, PackageDefinition definition, string? oldName)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(definition);
        var name = definition.Name.Trim();
        if (name.Length == 0)
        {
            throw new ArgumentException("The package needs a name.");
        }
        definition.Name = name;

        var current = oldName is null ? null : repo.Get(oldName);
        var clash = repo.List().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                                                   (current is null || !SameFolder(p.Directory, current.Directory)));
        if (clash is not null)
        {
            throw new ArgumentException($"There's already a package called '{clash.Name}'.");
        }

        var target = repo.FolderFor(name);
        if (current is null)
        {
            if (Directory.Exists(target))
            {
                throw new ArgumentException($"A package folder called '{System.IO.Path.GetFileName(target)}' already exists.");
            }
            return PackageRepository.Save(target, definition);
        }

        var directory = current.Directory;
        if (!SameFolder(directory, target))
        {
            if (Directory.Exists(target) && !directory.Equals(target, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"A package folder called '{System.IO.Path.GetFileName(target)}' already exists.");
            }
            MoveFolder(directory, target);
            directory = target;
        }
        return PackageRepository.Save(directory, definition);
    }

    /// <summary>Copies a package, with its files, under a new name.</summary>
    public static StoredPackage Copy(this PackageRepository repo, string name, string newName)
    {
        ArgumentNullException.ThrowIfNull(repo);
        var source = repo.Get(name);
        var definition = PackageYaml.Parse(File.ReadAllText(source.File));
        definition.Name = newName.Trim();
        var copy = repo.SaveEdited(definition, null);
        CopyFolder(source.FilesPath, copy.FilesPath);
        return copy;
    }

    /// <summary>Deletes a package and its files.</summary>
    public static void Delete(this PackageRepository repo, string name)
    {
        ArgumentNullException.ThrowIfNull(repo);
        var package = repo.Get(name);
        Directory.Delete(package.Directory, recursive: true);
    }

    /// <summary>Every file in the package's files folder, by relative path.</summary>
    public static IReadOnlyList<PackageFile> Files(this StoredPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (!Directory.Exists(package.FilesPath))
        {
            return [];
        }
        return [.. Directory.EnumerateFiles(package.FilesPath, "*", SearchOption.AllDirectories)
            .Select(f => new PackageFile(System.IO.Path.GetRelativePath(package.FilesPath, f), new FileInfo(f).Length))
            .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// The full path of a file in the package's files folder. Refuses anything that would
    /// end up outside it (such as "..\..\Windows\win.ini").
    /// </summary>
    public static string FilePath(this StoredPackage package, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(package);
        var cleaned = (relativePath ?? string.Empty).Replace('\\', '/').Trim().Trim('/');
        if (cleaned.Length == 0 || cleaned.Split('/').Any(part => part is "" or "." or ".." || part.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 || part.Contains(':', StringComparison.Ordinal)))
        {
            throw new ArgumentException($"'{relativePath}' isn't a valid file name.");
        }
        var root = System.IO.Path.GetFullPath(package.FilesPath);
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, cleaned.Replace('/', System.IO.Path.DirectorySeparatorChar)));
        if (!full.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"'{relativePath}' isn't inside the package's files folder.");
        }
        return full;
    }

    /// <summary>Saves a file into the package (replacing one of the same name), from a stream.</summary>
    public static async Task<PackageFile> AddFileAsync(this StoredPackage package, string relativePath, Stream content, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var full = package.FilePath(relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        var temp = full + ".uploading";
        try
        {
            await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                await content.CopyToAsync(file, ct).ConfigureAwait(false);
            }
            File.Move(temp, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
        return new PackageFile(System.IO.Path.GetRelativePath(package.FilesPath, full), new FileInfo(full).Length);
    }

    /// <summary>Deletes a file from the package, and any folders it leaves empty.</summary>
    public static void DeleteFile(this StoredPackage package, string relativePath)
    {
        var full = package.FilePath(relativePath);
        if (!File.Exists(full))
        {
            throw new FileNotFoundException($"The package has no file called '{relativePath}'.");
        }
        File.Delete(full);
        var root = System.IO.Path.GetFullPath(package.FilesPath);
        for (var dir = System.IO.Path.GetDirectoryName(full); dir is not null && !dir.Equals(root, StringComparison.OrdinalIgnoreCase) && !Directory.EnumerateFileSystemEntries(dir).Any();
             dir = System.IO.Path.GetDirectoryName(dir))
        {
            Directory.Delete(dir);
        }
    }

    private static bool SameFolder(string a, string b) =>
        System.IO.Path.GetFullPath(a).TrimEnd(System.IO.Path.DirectorySeparatorChar)
            .Equals(System.IO.Path.GetFullPath(b).TrimEnd(System.IO.Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    private static void MoveFolder(string from, string to)
    {
        if (from.Equals(to, StringComparison.Ordinal))
        {
            return;
        }
        if (from.Equals(to, StringComparison.OrdinalIgnoreCase))
        {
            // Only the letter case changes: Windows needs a stop on the way.
            var temp = to + ".renaming";
            Directory.Move(from, temp);
            Directory.Move(temp, to);
            return;
        }
        Directory.Move(from, to);
    }

    private static void CopyFolder(string from, string to)
    {
        if (!Directory.Exists(from))
        {
            return;
        }
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = System.IO.Path.Combine(to, System.IO.Path.GetRelativePath(from, file));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

}
