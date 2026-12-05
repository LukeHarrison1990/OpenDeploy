namespace OpenDeploy.Core.Common;

/// <summary>Reads computer names typed or pasted by a person, or from a text or CSV file.</summary>
public static class ComputerNames
{
    private static readonly char[] Separators = [',', ';', ' ', '\t', '\r', '\n'];

    /// <summary>Names separated by new lines, commas, semicolons or spaces. Sorted, without duplicates.</summary>
    public static IReadOnlyList<string> Parse(IEnumerable<string> text)
    {
        var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in text.SelectMany(t => t.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            set.Add(n);
        }
        return [.. set];
    }

    public static IReadOnlyList<string> Parse(string text) => Parse([text]);

    /// <summary>
    /// The first column of each line of a text or CSV file. Skips blank lines, # comments
    /// and a "Name" or "ComputerName" header (as exported from Active Directory).
    /// </summary>
    public static IEnumerable<string> FromFileLines(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var first = line.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault()?.Trim('"');
            if (string.IsNullOrEmpty(first) || first.StartsWith('#') ||
                first.Equals("Name", StringComparison.OrdinalIgnoreCase) || first.Equals("ComputerName", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            yield return first;
        }
    }
}
