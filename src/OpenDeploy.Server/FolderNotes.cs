using OpenDeploy.Core.Common;

namespace OpenDeploy.Server;

/// <summary>
/// What changed when folders replaced groups: groups could share a package, folders can't, so
/// the server keeps each package in one folder when it starts. The console shows these notes
/// once, then clears them.
/// </summary>
internal static class FolderNotes
{
    private static string FileFor(OpenDeployPaths paths) => Path.Combine(paths.Root, "folder-changes.txt");

    public static List<string> Read(OpenDeployPaths paths)
    {
        var file = FileFor(paths);
        return File.Exists(file) ? [.. File.ReadAllLines(file).Where(l => l.Trim().Length > 0)] : [];
    }

    public static void Add(OpenDeployPaths paths, IEnumerable<string> notes)
    {
        Directory.CreateDirectory(paths.Root);
        File.AppendAllLines(FileFor(paths), notes);
    }

    public static void Clear(OpenDeployPaths paths)
    {
        var file = FileFor(paths);
        if (File.Exists(file))
        {
            File.Delete(file);
        }
    }
}
