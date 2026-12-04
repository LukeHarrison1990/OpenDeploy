using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace OpenDeploy.Agent;

/// <summary>The real computer, as seen by the runner (which runs as SYSTEM).</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsTargetSystem : ITargetSystem
{
    public string Architecture => RuntimeInformation.OSArchitecture switch
    {
        System.Runtime.InteropServices.Architecture.X64 => "x64",
        System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
        _ => "x86",
    };

    public string WindowsDirectory => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    public OsInfo Os
    {
        get
        {
            using var cv = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var build = cv?.GetValue("CurrentBuildNumber") as string ?? Environment.OSVersion.Version.Build.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var major = cv?.GetValue("CurrentMajorVersionNumber") is int m ? m : 10;
            var minor = cv?.GetValue("CurrentMinorVersionNumber") is int n ? n : 0;
            var caption = cv?.GetValue("ProductName") as string ?? "Windows";
            // Windows 11 still reports "Windows 10" in ProductName.
            if (int.TryParse(build, out var b) && b >= 22000 && caption.StartsWith("Windows 10", StringComparison.Ordinal))
            {
                caption = "Windows 11" + caption["Windows 10".Length..];
            }
            using var po = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ProductOptions");
            var productType = (po?.GetValue("ProductType") as string)?.ToUpperInvariant() switch
            {
                "WINNT" => "Workstation",
                "LANMANNT" => "DomainController",
                _ => "Server",
            };
            return new OsInfo($"{major}.{minor}.{build}", caption, productType);
        }
    }

    public bool IsUserLoggedOn()
    {
        // Each signed-in session (console or Remote Desktop) runs its own Explorer.
        var explorers = Process.GetProcessesByName("explorer");
        foreach (var p in explorers)
        {
            p.Dispose();
        }
        return explorers.Length > 0;
    }

    public IReadOnlyList<InstalledApp> GetInstalledApps()
    {
        var apps = new List<InstalledApp>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var uninstall = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (uninstall is null)
            {
                continue;
            }
            foreach (var name in uninstall.GetSubKeyNames())
            {
                using var key = uninstall.OpenSubKey(name);
                if (key?.GetValue("DisplayName") is not string displayName || displayName.Length == 0)
                {
                    continue;
                }
                apps.Add(new InstalledApp(
                    name,
                    displayName,
                    key.GetValue("DisplayVersion") as string,
                    key.GetValue("UninstallString") as string,
                    key.GetValue("QuietUninstallString") as string,
                    key.GetValue("WindowsInstaller") is int wi && wi == 1));
            }
        }
        return apps;
    }

    public bool FileExists(string path) => File.Exists(path);

    public string? GetFileVersion(string path)
    {
        var vi = FileVersionInfo.GetVersionInfo(path);
        return $"{vi.FileMajorPart}.{vi.FileMinorPart}.{vi.FileBuildPart}.{vi.FilePrivatePart}";
    }

    public RegistryLookup ReadRegistry(string path, string? valueName)
    {
        var (hive, subKey) = ParseRegistryPath(path);
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var key = root.OpenSubKey(subKey);
        if (key is null)
        {
            return new RegistryLookup(false, false, null);
        }
        if (valueName is null)
        {
            return new RegistryLookup(true, false, null);
        }
        var value = key.GetValue(valueName);
        var text = value switch
        {
            null => null,
            string[] multi => string.Join("\n", multi),
            byte[] bytes => Convert.ToHexString(bytes),
            IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };
        return new RegistryLookup(true, value is not null, text);
    }

    internal static (RegistryHive Hive, string SubKey) ParseRegistryPath(string path)
    {
        var p = path.Trim();
        if (p.StartsWith("Registry::", StringComparison.OrdinalIgnoreCase))
        {
            p = p["Registry::".Length..];
        }
        var sep = p.IndexOf('\\', StringComparison.Ordinal);
        var root = (sep < 0 ? p : p[..sep]).TrimEnd(':').ToUpperInvariant();
        var rest = sep < 0 ? string.Empty : p[(sep + 1)..];
        var hive = root switch
        {
            "HKLM" or "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
            "HKU" or "HKEY_USERS" => RegistryHive.Users,
            "HKCR" or "HKEY_CLASSES_ROOT" => RegistryHive.ClassesRoot,
            "HKCC" or "HKEY_CURRENT_CONFIG" => RegistryHive.CurrentConfig,
            _ => throw new ArgumentException($"'{path}' isn't a registry path OpenDeploy can read. Use HKLM:\\..., HKU:\\... or HKCR:\\... (HKCU is the SYSTEM account's own on a target)."),
        };
        return (hive, rest);
    }

    public string ExpandEnvironment(string text) => Environment.ExpandEnvironmentVariables(text);

    public void Restart(int delaySeconds, string message)
    {
        var shutdown = Path.Combine(WindowsDirectory, "System32", "shutdown.exe");
        using var p = Process.Start(new ProcessStartInfo(shutdown, $"/r /t {delaySeconds} /c \"{message}\" /d p:4:1")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        });
    }
}
