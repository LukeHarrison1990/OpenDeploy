using OpenDeploy.Core.Common;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Cli;

/// <summary>
/// opendeploy folder list | show ("group" still works). Folders are made in the console, or as
/// YAML files in the Groups folder.
/// </summary>
internal static class GroupCommands
{
    public static int List(OpenDeployPaths paths)
    {
        var folders = new GroupRepository(paths.Groups);
        var all = folders.List();
        if (all.Count == 0)
        {
            Console.WriteLine($"No package folders yet. Make one in the OpenDeploy Console, or add a YAML file to {paths.Groups}.");
            return 0;
        }
        void Print(PackageGroup f, int depth)
        {
            Console.WriteLine($"{new string(' ', depth * 2)}{f.Name}/");
            foreach (var child in all.Where(c => f.Name.Equals(c.Parent, StringComparison.OrdinalIgnoreCase)))
            {
                Print(child, depth + 1);
            }
            foreach (var p in f.Packages)
            {
                Console.WriteLine($"{new string(' ', (depth + 1) * 2)}{p}");
            }
        }
        foreach (var f in all.Where(f => f.Parent is null))
        {
            Print(f, 0);
        }
        return 0;
    }

    public static int Show(OpenDeployPaths paths, string name)
    {
        var group = new GroupRepository(paths.Groups).Get(name);
        Console.WriteLine(group.Parent is null ? group.Name : $"{group.Name} (in {group.Parent})");
        if (group.Description is not null)
        {
            Console.WriteLine(group.Description);
        }
        Console.WriteLine();
        var folders = new GroupRepository(paths.Groups);
        var everything = folders.PackagesIn(group.Name);
        for (var i = 0; i < everything.Count; i++)
        {
            var home = folders.FolderOf(everything[i])?.Name;
            Console.WriteLine($"  {i + 1}. {everything[i]}{(home is not null && !home.Equals(group.Name, StringComparison.OrdinalIgnoreCase) ? $"  (in {home})" : string.Empty)}");
        }
        Console.WriteLine();
        Console.WriteLine(group.ContinueAfterFailure
            ? "If a package fails on a computer, the next one still runs."
            : "If a package fails on a computer, the rest don't run there.");
        var problems = GroupRepository.Problems(group, new PackageRepository(paths));
        foreach (var p in problems)
        {
            Output.Error(p);
        }
        return problems.Count == 0 ? 0 : 1;
    }
}
