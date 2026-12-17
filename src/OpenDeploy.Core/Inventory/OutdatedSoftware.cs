using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using OpenDeploy.Core.Common;

namespace OpenDeploy.Core.Inventory;

/// <summary>A program older than the version a package installs.</summary>
/// <param name="User">Whose it is, if it's installed for one user rather than the computer.</param>
public sealed record OutdatedProgram(string Program, string? Installed, string? User, string Package, string PackageVersion);

/// <summary>
/// Which programs on a computer are older than the packages that install them. A package knows
/// what it installs from its Application condition (as library packages have), so only programs
/// some package covers can be out of date.
/// </summary>
public static class OutdatedSoftware
{
    private static readonly ConcurrentDictionary<string, Regex> Patterns = new(StringComparer.Ordinal);

    public static IReadOnlyList<OutdatedProgram> Find(IEnumerable<InstalledProgram> software, IReadOnlyList<VersionCheckedPackage> packages)
    {
        ArgumentNullException.ThrowIfNull(software);
        ArgumentNullException.ThrowIfNull(packages);
        var list = new List<OutdatedProgram>();
        if (packages.Count == 0)
        {
            return list;
        }
        foreach (var program in software)
        {
            if (PackageFor(program.Name, packages) is not { } package)
            {
                continue;
            }
            // No version: it can't be compared, so it isn't called out of date.
            if (!string.IsNullOrWhiteSpace(program.Version) && VersionComparer.Instance.Compare(program.Version, package.Version) < 0)
            {
                list.Add(new OutdatedProgram(program.Name, program.Version, program.User, package.Package, package.Version));
            }
        }
        return list;
    }

    /// <summary>The package that installs a program (by its name in Programs and Features), if any.</summary>
    public static VersionCheckedPackage? PackageFor(string program, IReadOnlyList<VersionCheckedPackage> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        foreach (var p in packages)
        {
            foreach (var pattern in p.Patterns)
            {
                if (Patterns.GetOrAdd(pattern, Wildcard.ToRegex).IsMatch(program))
                {
                    return p;
                }
            }
        }
        return null;
    }
}
