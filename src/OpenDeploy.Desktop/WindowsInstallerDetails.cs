using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenDeploy.Core.Packages;

namespace OpenDeploy.Desktop;

/// <summary>
/// Reads an installer's name, version and publisher with Windows' own tools: the Windows
/// Installer API for MSIs, and the version resource for EXEs.
/// </summary>
internal sealed partial class WindowsInstallerDetails : IInstallerDetailsReader
{
    private const uint Success = 0;
    private const uint NoMoreItems = 259;
    private const uint MoreData = 234;

    public InstallerDetails? ReadMsi(string path)
    {
        // Read-only (the "persist" argument is MSIDBOPEN_READONLY, which is 0).
        if (MsiOpenDatabaseW(path, 0, out var database) != Success)
        {
            return null;
        }
        try
        {
            var properties = ReadProperties(database);
            return new InstallerDetails(
                properties.GetValueOrDefault("ProductName"),
                properties.GetValueOrDefault("ProductVersion"),
                properties.GetValueOrDefault("Manufacturer"),
                properties.GetValueOrDefault("ProductCode"));
        }
        finally
        {
            _ = MsiCloseHandle(database);
        }
    }

    public InstallerDetails? ReadExe(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        var version = Clean(info.ProductVersion) ?? Clean(info.FileVersion);
        var name = Clean(info.ProductName) ?? Clean(info.FileDescription);
        return name is null && version is null ? null : new InstallerDetails(name, version, Clean(info.CompanyName));
    }

    private static Dictionary<string, string> ReadProperties(nint database)
    {
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        if (MsiDatabaseOpenViewW(database, "SELECT `Property`, `Value` FROM `Property`", out var view) != Success)
        {
            return properties;
        }
        try
        {
            if (MsiViewExecute(view, 0) != Success)
            {
                return properties;
            }
            while (MsiViewFetch(view, out var record) == Success)
            {
                try
                {
                    if (GetString(record, 1) is { } name && GetString(record, 2) is { } value)
                    {
                        properties[name] = value;
                    }
                }
                finally
                {
                    _ = MsiCloseHandle(record);
                }
            }
        }
        finally
        {
            _ = MsiCloseHandle(view);
        }
        return properties;
    }

    private static unsafe string? GetString(nint record, uint field)
    {
        var size = 256u;
        var buffer = new char[size];
        fixed (char* p = buffer)
        {
            var result = MsiRecordGetStringW(record, field, p, ref size);
            if (result == Success)
            {
                return new string(p, 0, (int)size);
            }
            if (result != MoreData)
            {
                return null;
            }
        }
        // Too long for the first buffer: size now holds the length needed.
        size++;
        buffer = new char[size];
        fixed (char* p = buffer)
        {
            return MsiRecordGetStringW(record, field, p, ref size) == Success ? new string(p, 0, (int)size) : null;
        }
    }

    [LibraryImport("msi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint MsiOpenDatabaseW(string databasePath, nint persist, out nint database);

    [LibraryImport("msi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint MsiDatabaseOpenViewW(nint database, string query, out nint view);

    [LibraryImport("msi.dll")]
    private static partial uint MsiViewExecute(nint view, nint record);

    [LibraryImport("msi.dll")]
    private static partial uint MsiViewFetch(nint view, out nint record);

    [LibraryImport("msi.dll")]
    private static unsafe partial uint MsiRecordGetStringW(nint record, uint field, char* value, ref uint size);

    [LibraryImport("msi.dll")]
    private static partial uint MsiCloseHandle(nint handle);
}
