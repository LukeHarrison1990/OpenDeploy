namespace OpenDeploy.Core.Library;

/// <summary>Silent switches and success codes for a WinGet installer.</summary>
public static class InstallerCommandLine
{
    /// <summary>
    /// Extra parameters for the Install step. MSI files get /qn /norestart from the
    /// runner itself, so only the manifest's custom switches are added for them.
    /// </summary>
    public static string Arguments(WinGetInstaller installer)
    {
        var silent = installer.SilentSwitch;
        var custom = installer.CustomSwitch ?? string.Empty;
        var args = installer.InstallerType switch
        {
            "msi" or "wix" => string.Empty,
            "nullsoft" => silent ?? "/S",
            "inno" => InnoArguments(installer, silent, custom),
            "burn" => silent ?? "/quiet /norestart",
            _ => silent ?? string.Empty,
        };
        // Silent and custom switches sometimes overlap; drop exact duplicates.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tokens = $"{args} {custom}".Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(seen.Add);
        return string.Join(' ', tokens);
    }

    private static string InnoArguments(WinGetInstaller installer, string? silent, string custom)
    {
        var a = silent ?? "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-";
        if (installer.Scope == "machine" && !$"{a} {custom}".Contains("ALLUSERS", StringComparison.OrdinalIgnoreCase))
        {
            a += " /ALLUSERS";
        }
        return a;
    }

    private static readonly string[] SuccessResponses = ["alreadyInstalled", "rebootRequiredToFinish", "rebootInitiated"];

    public static List<long> SuccessCodes(WinGetInstaller installer)
    {
        var codes = new List<long> { 0, 3010, 1641 };
        foreach (var c in installer.InstallerSuccessCodes)
        {
            if (!codes.Contains(c)) codes.Add(c);
        }
        foreach (var (code, response) in installer.ExpectedReturnCodes)
        {
            if (SuccessResponses.Contains(response, StringComparer.OrdinalIgnoreCase) && !codes.Contains(code))
            {
                codes.Add(code);
            }
        }
        return codes;
    }
}
