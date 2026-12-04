using OpenDeploy.Core.Yaml;

namespace OpenDeploy.Core.Library;

/// <summary>
/// Picks the installer best suited to silent, machine-wide deployment as SYSTEM:
/// the wanted architecture (falling back to neutral, then x86 for x64), MSI or
/// EXE by preference, the wanted locale, and never a per-user installer.
/// </summary>
public static class InstallerSelector
{
    private static readonly string[] Inherited =
    [
        "InstallerType", "Scope", "InstallerSwitches", "InstallerSuccessCodes", "ExpectedReturnCodes",
        "ProductCode", "AppsAndFeaturesEntries", "Platform", "MinimumOSVersion", "InstallerLocale",
        "NestedInstallerType", "InstallModes",
    ];

    private static readonly string[] Supported = ["msi", "wix", "burn", "nullsoft", "inno", "exe"];

    public static IReadOnlyList<WinGetInstaller> Merge(YamlMap manifest)
    {
        var result = new List<WinGetInstaller>();
        foreach (var raw in manifest.GetMaps("Installers"))
        {
            var merged = new YamlMap();
            foreach (var key in Inherited)
            {
                if (manifest.TryGetValue(key, out var v) && v is not null)
                {
                    merged[key] = v;
                }
            }
            foreach (var (key, value) in raw)
            {
                if (key.Equals("InstallerSwitches", StringComparison.OrdinalIgnoreCase)
                    && merged.GetMap("InstallerSwitches") is { } baseSwitches && value is YamlMap own)
                {
                    var switches = new YamlMap();
                    foreach (var (k, v) in baseSwitches) switches[k] = v;
                    foreach (var (k, v) in own) switches[k] = v;
                    merged["InstallerSwitches"] = switches;
                }
                else
                {
                    merged[key] = value;
                }
            }
            result.Add(new WinGetInstaller(merged));
        }
        return result;
    }

    public static WinGetInstaller Select(YamlMap manifest, InstallerPreferences prefs)
    {
        var archRank = prefs.Architecture.ToLowerInvariant() switch
        {
            "x86" => new Dictionary<string, int> { ["x86"] = 0, ["neutral"] = 1 },
            "arm64" => new Dictionary<string, int> { ["arm64"] = 0, ["neutral"] = 1, ["x64"] = 2, ["x86"] = 3 },
            _ => new Dictionary<string, int> { ["x64"] = 0, ["neutral"] = 1, ["x86"] = 2 },
        };
        var preferMsi = !string.Equals(prefs.PreferType, "exe", StringComparison.OrdinalIgnoreCase);

        WinGetInstaller? best = null;
        var bestRank = int.MaxValue;
        foreach (var i in Merge(manifest))
        {
            if (!archRank.TryGetValue(i.Architecture, out var a)) continue;
            if (i.Scope == "user") continue;                                  // runs as SYSTEM: machine-wide only
            if (i.Platforms.Count > 0 && !i.Platforms.Contains("Windows.Desktop", StringComparer.OrdinalIgnoreCase)) continue;
            if (!Supported.Contains(i.InstallerType)) continue;               // zip, msix, portable: not yet
            if (i.InstallerType == "exe" && string.IsNullOrWhiteSpace(i.SilentSwitch)) continue; // can't run silently
            if (string.IsNullOrWhiteSpace(i.Url)) continue;

            var typeRank = preferMsi
                ? (i.IsMsi ? 0 : i.InstallerType is "nullsoft" or "inno" or "burn" ? 1 : 2)
                : (i.IsMsi ? 1 : 0);
            var loc = i.Locale;
            var locRank = string.Equals(loc, prefs.Locale, StringComparison.OrdinalIgnoreCase) ? 0
                : string.IsNullOrEmpty(loc) ? 1
                : loc.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? 2 : 3;
            var scopeRank = i.Scope == "machine" ? 0 : 1;

            var rank = (a * 1000) + (typeRank * 100) + (locRank * 10) + scopeRank;
            if (rank < bestRank)
            {
                best = i;
                bestRank = rank;
            }
        }
        return best ?? throw new NoSuitableInstallerException(
            $"No installer suitable for silent, machine-wide deployment on {prefs.Architecture}. It needs an MSI, or an EXE with known silent switches; " +
            "per-user, MSIX and ZIP installers aren't supported yet.");
    }
}
