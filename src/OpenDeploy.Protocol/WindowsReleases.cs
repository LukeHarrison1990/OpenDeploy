namespace OpenDeploy.Protocol;

/// <summary>A Windows release, recognised by its version number and whether it's a server.</summary>
/// <param name="Name">As stored in packages, e.g. Windows11 (PDQ Deploy uses the same names).</param>
/// <param name="MinVersion">The release's first version, e.g. 10.0.22000.</param>
/// <param name="BelowVersion">The next release's first version, or null for the newest.</param>
public sealed record WindowsRelease(string Name, string Label, bool Server, string MinVersion, string? BelowVersion);

/// <summary>The Windows releases an OS condition can name.</summary>
public static class WindowsReleases
{
    public static readonly IReadOnlyList<WindowsRelease> All =
    [
        new("Windows7", "Windows 7", false, "6.1", "6.2"),
        new("Windows8", "Windows 8", false, "6.2", "6.3"),
        new("Windows81", "Windows 8.1", false, "6.3", "6.4"),
        new("Windows10", "Windows 10", false, "10.0", "10.0.22000"),
        new("Windows11", "Windows 11", false, "10.0.22000", null),
        new("Server2008", "Server 2008", true, "6.0", "6.1"),
        new("Server2008R2", "Server 2008 R2", true, "6.1", "6.2"),
        new("Server2012", "Server 2012", true, "6.2", "6.3"),
        new("Server2012R2", "Server 2012 R2", true, "6.3", "6.4"),
        new("Server2016", "Server 2016", true, "10.0", "10.0.17763"),
        new("Server2019", "Server 2019", true, "10.0.17763", "10.0.20348"),
        new("Server2022", "Server 2022", true, "10.0.20348", "10.0.26100"),
        new("Server2025", "Server 2025", true, "10.0.26100", null),
    ];

    public static WindowsRelease? Find(string name) =>
        All.FirstOrDefault(r => r.Name.Equals(name.Replace(" ", string.Empty, StringComparison.Ordinal).Replace(".", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a computer (version like 10.0.22631, product type Workstation, Server or DomainController) is this release.</summary>
    public static bool Matches(WindowsRelease release, string version, string productType)
    {
        ArgumentNullException.ThrowIfNull(release);
        var isServer = !string.Equals(productType, "Workstation", StringComparison.OrdinalIgnoreCase);
        return isServer == release.Server &&
               Compare(version, release.MinVersion) >= 0 &&
               (release.BelowVersion is null || Compare(version, release.BelowVersion) < 0);
    }

    /// <summary>Compares dotted version numbers part by part (missing parts count as 0).</summary>
    public static int Compare(string a, string b)
    {
        var x = a.Split('.');
        var y = b.Split('.');
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var p = i < x.Length && long.TryParse(x[i], out var xv) ? xv : 0;
            var q = i < y.Length && long.TryParse(y[i], out var yv) ? yv : 0;
            if (p != q)
            {
                return p.CompareTo(q);
            }
        }
        return 0;
    }
}
