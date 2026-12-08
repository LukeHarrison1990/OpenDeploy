using System.IO.Compression;
using System.Text;
using System.Text.Json;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Core.Import;

/// <summary>What an export holds, for the preview before importing it.</summary>
public sealed record ArchiveContents(IReadOnlyList<PackageDefinition> Packages, IReadOnlyList<PackageGroup> Groups, bool IncludesFiles);

/// <summary>
/// OpenDeploy's export file (.odpack): a zip holding packages (package.yaml and, optionally,
/// their files) and package groups, to move them to another OpenDeploy Server or keep a copy.
/// </summary>
/// <remarks>
/// Layout: opendeploy.json (what it is), packages/1/package.yaml, packages/1/files/...,
/// groups/1.yaml. With files included, installers that a package uses from where they are
/// (e.g. \\server\share) are put in the export too, so it works anywhere.
/// </remarks>
public static class PackageArchive
{
    public const string Extension = ".odpack";
    private const string Manifest = "opendeploy.json";
    private const string Format = "OpenDeploy packages";

    private sealed record ManifestData(string Format, int Version, string Created, bool IncludesFiles);

    /// <summary>
    /// Writes an export. Groups bring their packages, and packages bring the packages their
    /// steps run, so the export is complete. Returns notes about anything left out.
    /// </summary>
    public static List<string> Write(Stream output, PackageRepository packages, GroupRepository groups,
        IEnumerable<string> packageNames, IEnumerable<string> groupNames, bool includeFiles)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(groups);
        var notes = new List<string>();
        // A folder brings the folders inside it; parents come before the folders inside them.
        var all = groups.List();
        var chosenGroups = new List<PackageGroup>();
        void AddFolder(PackageGroup f)
        {
            if (chosenGroups.Any(c => c.Name.Equals(f.Name, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }
            chosenGroups.Add(f);
            foreach (var child in all.Where(c => f.Name.Equals(c.Parent, StringComparison.OrdinalIgnoreCase)))
            {
                AddFolder(child);
            }
        }
        foreach (var name in groupNames)
        {
            AddFolder(groups.Get(name));
        }
        // A folder whose parent isn't exported goes to the top level where it's imported.
        chosenGroups = [.. chosenGroups.Select(g => new PackageGroup
        {
            Name = g.Name,
            Description = g.Description,
            Parent = chosenGroups.Any(c => c.Name.Equals(g.Parent, StringComparison.OrdinalIgnoreCase)) ? g.Parent : null,
            Packages = g.Packages,
            ContinueAfterFailure = g.ContinueAfterFailure,
        })];
        var queue = new Queue<string>(packageNames.Concat(chosenGroups.SelectMany(g => g.Packages)));
        var chosen = new List<StoredPackage>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.Count > 0)
        {
            var name = queue.Dequeue();
            if (!seen.Add(name))
            {
                continue;
            }
            var p = packages.Find(name);
            if (p is null)
            {
                notes.Add($"There's no package called '{name}', so it isn't in the export.");
                continue;
            }
            chosen.Add(p);
            foreach (var s in p.Definition.Steps.Where(s => s.Type == StepTypes.Nested && s.Package is not null))
            {
                queue.Enqueue(s.Package!);
            }
        }
        if (chosen.Count == 0)
        {
            throw new ArgumentException("Choose at least one package or folder to export.");
        }

        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        WriteText(zip, Manifest, JsonSerializer.Serialize(new ManifestData(Format, 1, DateTimeOffset.Now.ToString("O"), includeFiles)));
        for (var i = 0; i < chosen.Count; i++)
        {
            var p = chosen[i];
            var folder = $"packages/{i + 1}/";
            // Work on a copy of the definition: outside files may be pointed at their copies in the export.
            var def = PackageYaml.Parse(PackageYaml.Serialize(p.Definition));
            if (includeFiles)
            {
                if (Directory.Exists(p.FilesPath))
                {
                    foreach (var file in Directory.EnumerateFiles(p.FilesPath, "*", SearchOption.AllDirectories))
                    {
                        AddFile(zip, folder + "files/" + Path.GetRelativePath(p.FilesPath, file).Replace('\\', '/'), file);
                    }
                }
                notes.AddRange(PackOutsideFiles(zip, folder, def).Select(n => $"{p.Name}: {n}"));
            }
            WriteText(zip, folder + "package.yaml", PackageYaml.Serialize(def));
        }
        for (var i = 0; i < chosenGroups.Count; i++)
        {
            WriteText(zip, $"groups/{i + 1}.yaml", GroupRepository.Serialize(chosenGroups[i]));
        }
        return notes;
    }

    /// <summary>Reads what an export holds without unpacking its files.</summary>
    public static ArchiveContents Read(string path)
    {
        using var zip = Open(path, out var manifest);
        return new ArchiveContents(
            [.. PackageEntries(zip).Select(e => PackageYaml.Parse(ReadText(e)))],
            [.. GroupEntries(zip).Select(e => GroupRepository.Parse(ReadText(e), Path.GetFileNameWithoutExtension(e.Name)))],
            manifest.IncludesFiles);
    }

    /// <summary>Unpacks an export into a folder, ready for <see cref="PackageImport.Apply"/>.</summary>
    public static (List<ImportItem> Items, List<PackageGroup> Groups) Unpack(string path, string folder)
    {
        using var zip = Open(path, out _);
        var root = Path.GetFullPath(folder);
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("packages/", StringComparison.Ordinal) && !e.FullName.EndsWith('/')))
        {
            var target = Path.GetFullPath(Path.Combine(root, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"The export has a file outside its own folders ({entry.FullName}).");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
        var items = new List<ImportItem>();
        foreach (var entry in PackageEntries(zip))
        {
            var dir = Path.Combine(root, Path.GetDirectoryName(entry.FullName.Replace('/', Path.DirectorySeparatorChar))!);
            items.Add(new ImportItem(PackageYaml.Parse(ReadText(entry)), Path.Combine(dir, "files")));
        }
        var groups = GroupEntries(zip).Select(e => GroupRepository.Parse(ReadText(e), Path.GetFileNameWithoutExtension(e.Name))).ToList();
        return (items, groups);
    }

    private static ZipArchive Open(string path, out ManifestData manifest)
    {
        ZipArchive zip;
        try
        {
            zip = ZipFile.OpenRead(path);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("This isn't an OpenDeploy export: it isn't a zip file.", ex);
        }
        var entry = zip.GetEntry(Manifest);
        ManifestData? data = null;
        try
        {
            data = entry is null ? null : JsonSerializer.Deserialize<ManifestData>(ReadText(entry));
        }
        catch (JsonException)
        {
        }
        if (data is null || data.Format != Format)
        {
            zip.Dispose();
            throw new InvalidDataException("This isn't an OpenDeploy export.");
        }
        if (data.Version > 1)
        {
            zip.Dispose();
            throw new InvalidDataException("This export was made by a newer version of OpenDeploy. Update OpenDeploy to import it.");
        }
        manifest = data;
        return zip;
    }

    private static IEnumerable<ZipArchiveEntry> PackageEntries(ZipArchive zip) =>
        zip.Entries.Where(e => e.FullName.StartsWith("packages/", StringComparison.Ordinal) && e.FullName.Count(c => c == '/') == 2 && e.Name == "package.yaml")
            .OrderBy(e => int.TryParse(e.FullName.Split('/')[1], out var n) ? n : int.MaxValue);

    private static IEnumerable<ZipArchiveEntry> GroupEntries(ZipArchive zip) =>
        zip.Entries.Where(e => e.FullName.StartsWith("groups/", StringComparison.Ordinal) && e.Name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => int.TryParse(Path.GetFileNameWithoutExtension(e.Name), out var n) ? n : int.MaxValue);   // parents first

    /// <summary>Puts a package's outside installers in the export and points its steps at them.</summary>
    private static List<string> PackOutsideFiles(ZipArchive zip, string folder, PackageDefinition def)
    {
        var notes = new List<string>();
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in def.Steps)
        {
            try
            {
                if (step.Type == StepTypes.Install && PackageFilePaths.IsExternal(step.File))
                {
                    var name = Path.GetFileName(step.File!);
                    if (step.IncludeFolder)
                    {
                        var dir = Path.GetDirectoryName(step.File!)!;
                        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                        {
                            var entry = Path.GetRelativePath(dir, file).Replace('\\', '/');
                            if (added.Add(entry))
                            {
                                AddFile(zip, folder + "files/" + entry, file);
                            }
                        }
                        step.IncludeFolder = false;
                    }
                    else if (added.Add(name))
                    {
                        AddFile(zip, folder + "files/" + name, step.File!);
                    }
                    step.File = name;
                }
                else if (step.Type == StepTypes.FileCopy && PackageFilePaths.IsExternal(step.Source))
                {
                    var name = Path.GetFileName(step.Source!.TrimEnd('\\', '/'));
                    if (Directory.Exists(step.Source))
                    {
                        foreach (var file in Directory.EnumerateFiles(step.Source, "*", SearchOption.AllDirectories))
                        {
                            AddFile(zip, $"{folder}files/{name}/{Path.GetRelativePath(step.Source, file).Replace('\\', '/')}", file);
                        }
                    }
                    else if (added.Add(name))
                    {
                        AddFile(zip, folder + "files/" + name, step.Source);
                    }
                    step.Source = name;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notes.Add($"couldn't read {step.File ?? step.Source} ({ex.Message}), so the export still points to it.");
            }
        }
        return notes;
    }

    private static void AddFile(ZipArchive zip, string name, string path)
    {
        // Read first, so a file that can't be read doesn't leave an empty entry behind.
        using var input = File.OpenRead(path);
        var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
        entry.LastWriteTime = File.GetLastWriteTime(path);
        using var stream = entry.Open();
        input.CopyTo(stream);
    }

    private static void WriteText(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        var bytes = Encoding.UTF8.GetBytes(text);
        stream.Write(bytes);
    }

    private static string ReadText(ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
