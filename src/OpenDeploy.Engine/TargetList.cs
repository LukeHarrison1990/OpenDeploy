namespace OpenDeploy.Engine;

/// <summary>Builds a list of computer names from names given directly and from a text or CSV file.</summary>
public static class TargetList
{
    private static readonly char[] Separators = [',', ';', ' ', '\t'];

    public static IReadOnlyList<string> Build(IEnumerable<string> names, string? file = null)
    {
        var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in names.SelectMany(n => n.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            set.Add(n);
        }
        if (file is not null)
        {
            foreach (var line in File.ReadLines(file))
            {
                var first = line.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
                if (first is null || first.StartsWith('#') || first.Equals("Name", StringComparison.OrdinalIgnoreCase) || first.Equals("ComputerName", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                set.Add(first.Trim('"'));
            }
        }
        return [.. set];
    }
}
