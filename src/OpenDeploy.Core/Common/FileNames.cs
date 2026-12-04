namespace OpenDeploy.Core.Common;

public static class FileNames
{
    private static readonly char[] Invalid =
    [
        '"', '<', '>', '|', ':', '*', '?', '\\', '/',
        .. Enumerable.Range(0, 32).Select(i => (char)i),
    ];

    /// <summary>
    /// Turns a package or file name into one that is valid on Windows, the same
    /// way the PowerShell prototype did, so both find the same folders.
    /// </summary>
    public static string Safe(string name)
    {
        var chars = name.Select(c => Array.IndexOf(Invalid, c) >= 0 ? '_' : c).ToArray();
        var safe = new string(chars).Trim().TrimEnd('.');
        return safe.Length == 0 ? "Package" : safe;
    }
}
