using OpenDeploy.Core.Common;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Cli;

/// <summary>opendeploy group list | show. Groups are made in the console, or as YAML files in the Groups folder.</summary>
internal static class GroupCommands
{
    public static int List(OpenDeployPaths paths)
    {
        var groups = new GroupRepository(paths.Groups).List();
        if (groups.Count == 0)
        {
            Console.WriteLine($"No package groups yet. Make one in the OpenDeploy Console, or add a YAML file to {paths.Groups}.");
            return 0;
        }
        foreach (var g in groups)
        {
            Console.WriteLine($"{g.Name,-30} {string.Join(", ", g.Packages)}");
        }
        return 0;
    }

    public static int Show(OpenDeployPaths paths, string name)
    {
        var group = new GroupRepository(paths.Groups).Get(name);
        Console.WriteLine(group.Name);
        if (group.Description is not null)
        {
            Console.WriteLine(group.Description);
        }
        Console.WriteLine();
        for (var i = 0; i < group.Packages.Count; i++)
        {
            Console.WriteLine($"  {i + 1}. {group.Packages[i]}");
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
