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
///
/// It decides exactly as the package's own condition does when it's deployed, so the inventory
/// never says "out of date" about a computer the package would skip: only programs installed for
/// the whole computer count (a package can't update one user's copy), and if several entries
/// match (an old 32-bit one left behind, say), the newest version is the one that counts.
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
        var machineWide = software.Where(p => p.User is null).ToList();
        foreach (var package in packages)
        {
            var matching = machineWide.Where(p => package.Patterns.Any(pattern => Matches(pattern, p.Name))).ToList();
            if (matching.Count == 0)
            {
                continue;
            }
            var newest = matching.OrderByDescending(p => p.Version, VersionComparer.Instance).First();
            // No version: it can't be compared, so it isn't called out of date.
            if (!string.IsNullOrWhiteSpace(newest.Version) && VersionComparer.Instance.Compare(newest.Version, package.Version) < 0)
            {
                list.Add(new OutdatedProgram(newest.Name, newest.Version, null, package.Package, package.Version));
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
            if (p.Patterns.Any(pattern => Matches(pattern, program)))
            {
                return p;
            }
        }
        return null;
    }

    private static bool Matches(string pattern, string program) => Patterns.GetOrAdd(pattern, Wildcard.ToRegex).IsMatch(program);
}
