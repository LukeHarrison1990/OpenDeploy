using OpenDeploy.Core.Yaml;

namespace OpenDeploy.Core.Library;

/// <summary>A package version read from the WinGet community repository.</summary>
public sealed record WinGetPackage(
    string Id,
    string Version,
    string Name,
    string? Publisher,
    string? Description,
    YamlMap InstallerManifest);

/// <summary>
/// One installer from a WinGet manifest, with the manifest's top-level defaults
/// (installer type, scope, switches, ...) already merged in.
/// </summary>
public sealed class WinGetInstaller(YamlMap fields)
{
    public YamlMap Fields { get; } = fields;

    public string Architecture => (Fields.GetString("Architecture") ?? string.Empty).ToLowerInvariant();
    public string InstallerType => (Fields.GetString("InstallerType") ?? string.Empty).ToLowerInvariant();
    public string Scope => (Fields.GetString("Scope") ?? string.Empty).ToLowerInvariant();
    public string? Locale => Fields.GetString("InstallerLocale");
    public string? Url => Fields.GetString("InstallerUrl");
    public string? Sha256 => Fields.GetString("InstallerSha256");
    public string? MinimumOSVersion => Fields.GetString("MinimumOSVersion");
    public IReadOnlyList<string> Platforms => Fields.GetStringList("Platform");

    public YamlMap Switches => Fields.GetMap("InstallerSwitches") ?? new YamlMap();
    public string? SilentSwitch => Switches.GetString("Silent");
    public string? CustomSwitch => Switches.GetString("Custom");

    public IEnumerable<long> InstallerSuccessCodes => Fields.GetStringList("InstallerSuccessCodes")
        .Select(s => long.TryParse(s, out var v) ? (long?)v : null).Where(v => v is not null).Select(v => v!.Value);

    public IEnumerable<(long Code, string? Response)> ExpectedReturnCodes => Fields.GetMaps("ExpectedReturnCodes")
        .Select(m => (Code: m.GetLong("InstallerReturnCode"), Response: m.GetString("ReturnResponse")))
        .Where(e => e.Code is not null)
        .Select(e => (e.Code!.Value, e.Response));

    /// <summary>What the app registers in Programs and Features, when the manifest says.</summary>
    public string? DisplayName => Fields.GetMaps("AppsAndFeaturesEntries").Select(m => m.GetString("DisplayName")).FirstOrDefault(n => n is not null);
    public string? DisplayVersion => Fields.GetMaps("AppsAndFeaturesEntries").Select(m => m.GetString("DisplayVersion")).FirstOrDefault(n => n is not null);

    /// <summary>For a ZIP: what's inside it (an installer type, or "portable").</summary>
    public string NestedInstallerType => (Fields.GetString("NestedInstallerType") ?? string.Empty).ToLowerInvariant();

    /// <summary>For a ZIP: the files inside it to run, relative to the ZIP's root ("folder/setup.exe").</summary>
    public IReadOnlyList<string> NestedFiles => Fields.GetMaps("NestedInstallerFiles")
        .Select(m => m.GetString("RelativeFilePath")).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!).ToList();

    /// <summary>The installer is a ZIP file, with the real installer or the app itself inside.</summary>
    public bool IsZip => InstallerType == "zip";

    /// <summary>The kind of installer that actually runs: the one inside a ZIP, or the installer itself.</summary>
    public string EffectiveType => IsZip ? NestedInstallerType : InstallerType;

    /// <summary>A portable app: no installer, just files to put somewhere and run.</summary>
    public bool IsPortable => EffectiveType == "portable";

    public bool IsMsi => EffectiveType is "msi" or "wix";
}

/// <summary>What importing a package would give: its details, and the installer it would use or why it can't be deployed.</summary>
public sealed record WinGetDetails(string Id, string Name, string Version, string? Publisher, string? Description, string? Installer, string? Problem);

/// <summary>Which installer to pick when a package offers several.</summary>
public sealed record InstallerPreferences(string Architecture = "x64", string PreferType = "msi", string Locale = "en-US");

public sealed class NoSuitableInstallerException(string message) : Exception(message);
