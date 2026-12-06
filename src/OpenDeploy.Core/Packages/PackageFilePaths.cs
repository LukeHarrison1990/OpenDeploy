namespace OpenDeploy.Core.Packages;

/// <summary>Telling package files (setup.msi) from files that stay where they are (\\server\share\setup.msi).</summary>
public static class PackageFilePaths
{
    /// <summary>
    /// True for a full path (\\server\share\x.msi or C:\Installers\x.msi): the file stays where it is
    /// and the server copies it to each computer when it deploys. False for a name in the package's files.
    /// </summary>
    public static bool IsExternal(string? path) =>
        path is { Length: > 2 } p &&
        ((p[0] is '\\' or '/' && p[1] is '\\' or '/') || (char.IsAsciiLetter(p[0]) && p[1] == ':' && p[2] is '\\' or '/') ||
         Path.IsPathFullyQualified(p));
}
