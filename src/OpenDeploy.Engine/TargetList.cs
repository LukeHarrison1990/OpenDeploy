using OpenDeploy.Core.Common;

namespace OpenDeploy.Engine;

/// <summary>Builds a list of computer names from names given directly and from a text or CSV file.</summary>
public static class TargetList
{
    public static IReadOnlyList<string> Build(IEnumerable<string> names, string? file = null) =>
        ComputerNames.Parse(file is null ? names : names.Concat(ComputerNames.FromFileLines(File.ReadLines(file))));
}
