using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using OpenDeploy.Protocol;

namespace OpenDeploy.Agent.Inventory;

/// <summary>The real computer, as the runner sees it while scanning (as SYSTEM).</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsInventorySource(IProcessRunner processes) : IInventorySource
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string LoadedHive = "OpenDeployScan";

    public string ComputerName => Environment.MachineName;

    private static string WindowsDirectory => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    public OsDetails ReadOs()
    {
        using var cv = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var build = cv?.GetValue("CurrentBuildNumber") as string ?? Environment.OSVersion.Version.Build.ToString(CultureInfo.InvariantCulture);
        var major = cv?.GetValue("CurrentMajorVersionNumber") is int m ? m : 10;
        var minor = cv?.GetValue("CurrentMinorVersionNumber") is int n ? n : 0;
        var ubr = cv?.GetValue("UBR") is int u ? u : 0;
        var name = cv?.GetValue("ProductName") as string ?? "Windows";
        var buildNumber = int.TryParse(build, NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) ? b : (int?)null;
        // Windows 11 still says "Windows 10" in ProductName.
        if (buildNumber >= 22000 && name.StartsWith("Windows 10", StringComparison.Ordinal))
        {
            name = "Windows 11" + name["Windows 10".Length..];
        }
        using var po = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ProductOptions");
        var productType = (po?.GetValue("ProductType") as string)?.ToUpperInvariant() switch
        {
            "WINNT" => "Workstation",
            "LANMANNT" => "DomainController",
            _ => "Server",
        };
        DateTimeOffset? installed = cv?.GetValue("InstallDate") is int seconds && seconds > 0
            ? DateTimeOffset.FromUnixTimeSeconds((uint)seconds).ToLocalTime()
            : null;
        return new OsDetails
        {
            Name = name,
            Version = string.Create(CultureInfo.InvariantCulture, $"{major}.{minor}.{build}.{ubr}"),
            Release = cv?.GetValue("DisplayVersion") as string ?? cv?.GetValue("ReleaseId") as string,
            Build = buildNumber,
            ProductType = productType,
            Edition = cv?.GetValue("EditionID") as string,
            InstallDate = installed,
        };
    }

    public SystemInfo ReadSystem()
    {
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        using var cpu = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        DateTimeOffset? biosDate = bios?.GetValue("BIOSReleaseDate") is string d &&
            DateTimeOffset.TryParseExact(d, "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed) ? parsed : null;
        return new SystemInfo
        {
            Manufacturer = (bios?.GetValue("SystemManufacturer") as string)?.Trim(),
            Model = (bios?.GetValue("SystemProductName") as string)?.Trim(),
            BiosVersion = (bios?.GetValue("BIOSVersion") as string)?.Trim(),
            BiosDate = biosDate,
            Processor = (cpu?.GetValue("ProcessorNameString") as string)?.Trim(),
            LogicalProcessors = Environment.ProcessorCount,
            Architecture = RuntimeInformation.OSArchitecture switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                _ => "x86",
            },
            TimeZone = TimeZoneInfo.Local.StandardName,
            RestartPending = KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending") ||
                             KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"),
        };
    }

    private static bool KeyExists(string path)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        return key is not null;
    }

    public IReadOnlyList<SoftwareItem> ReadSoftware()
    {
        var items = new List<SoftwareItem>();
        foreach (var (view, arch) in new[] { (RegistryView.Registry64, "x64"), (RegistryView.Registry32, "x86") })
        {
            if (view == RegistryView.Registry64 && !Environment.Is64BitOperatingSystem)
            {
                continue;
            }
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var uninstall = hklm.OpenSubKey(UninstallPath);
            ReadUninstall(uninstall, Environment.Is64BitOperatingSystem ? arch : "x86", null, items);
        }

        // Programs installed for one user live in that user's registry hive. Signed-in users'
        // hives are loaded already; the others are loaded briefly from their NTUSER.DAT: only
        // for profiles used in the last few months, and only so many, as a lab PC can hold
        // hundreds of profiles.
        var loads = 0;
        foreach (var profile in Profiles().OrderByDescending(p => LastUsed(p.Path)))
        {
            try
            {
                using (var loaded = Registry.Users.OpenSubKey(profile.Sid + "\\" + UninstallPath))
                {
                    if (loaded is not null)
                    {
                        ReadUninstall(loaded, null, profile.User, items);
                        continue;
                    }
                }
                if (Registry.Users.OpenSubKey(profile.Sid) is { } signedIn)
                {
                    signedIn.Dispose();
                    continue; // loaded, but no per-user programs
                }
                var hive = Path.Combine(profile.Path, "NTUSER.DAT");
                if (!File.Exists(hive) || loads >= MaxHiveLoads || LastUsed(profile.Path) < DateTime.UtcNow.AddDays(-ProfileDays))
                {
                    continue;
                }
                loads++;
                if (!RunReg($"load \"HKU\\{LoadedHive}\" \"{hive}\""))
                {
                    continue;
                }
                try
                {
                    using var key = Registry.Users.OpenSubKey(LoadedHive + "\\" + UninstallPath);
                    ReadUninstall(key, null, profile.User, items);
                }
                finally
                {
                    RunReg($"unload \"HKU\\{LoadedHive}\"");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // One user's hive can't be read (it's in use or damaged): skip it.
            }
        }
        return items;
    }

    private const int MaxHiveLoads = 25;
    private const int ProfileDays = 120;

    private static DateTime LastUsed(string profilePath)
    {
        var hive = Path.Combine(profilePath, "NTUSER.DAT");
        return File.Exists(hive) ? File.GetLastWriteTimeUtc(hive) : DateTime.MinValue;
    }

    private bool RunReg(string arguments)
    {
        var reg = Path.Combine(WindowsDirectory, "System32", "reg.exe");
        var r = processes.RunAsync(reg, arguments, WindowsDirectory, TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();
        return r.ExitCode == 0 && !r.TimedOut;
    }

    private static void ReadUninstall(RegistryKey? uninstall, string? arch, string? user, List<SoftwareItem> items)
    {
        if (uninstall is null)
        {
            return;
        }
        foreach (var name in uninstall.GetSubKeyNames())
        {
            using var key = uninstall.OpenSubKey(name);
            if (key?.GetValue("DisplayName") is not string displayName || string.IsNullOrWhiteSpace(displayName))
            {
                continue;
            }
            // Hidden parts of other programs, and updates to them, aren't shown in Programs and Features either.
            if (key.GetValue("SystemComponent") is int sc && sc == 1 ||
                key.GetValue("ParentKeyName") is string ||
                key.GetValue("ReleaseType") is string rt && (rt.Contains("Update", StringComparison.OrdinalIgnoreCase) || rt.Equals("Hotfix", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            items.Add(new SoftwareItem
            {
                Name = displayName.Trim(),
                Version = (key.GetValue("DisplayVersion") as string)?.Trim() is { Length: > 0 } v ? v : null,
                Publisher = (key.GetValue("Publisher") as string)?.Trim() is { Length: > 0 } p ? p : null,
                InstallDate = InstallDate(key.GetValue("InstallDate") as string),
                Architecture = arch,
                User = user,
                WindowsInstaller = key.GetValue("WindowsInstaller") is int wi && wi == 1,
            });
        }
    }

    /// <summary>20241203 as 2024-12-03; anything else as it is.</summary>
    private static string? InstallDate(string? text) =>
        text is { Length: 8 } && DateTime.TryParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private sealed record Profile(string Sid, string Path, string User);

    /// <summary>Profiles of real users (local, domain and Microsoft Entra accounts).</summary>
    private static List<Profile> Profiles()
    {
        var list = new List<Profile>();
        using var profiles = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        if (profiles is null)
        {
            return list;
        }
        foreach (var sid in profiles.GetSubKeyNames())
        {
            if (!sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) && !sid.StartsWith("S-1-12-1-", StringComparison.Ordinal))
            {
                continue;
            }
            using var key = profiles.OpenSubKey(sid);
            if (key?.GetValue("ProfileImagePath") is not string raw)
            {
                continue;
            }
            var path = Environment.ExpandEnvironmentVariables(raw);
            list.Add(new Profile(sid, path, AccountName(sid) ?? Path.GetFileName(path)));
        }
        return list;
    }

    private static string? AccountName(string sid)
    {
        try
        {
            return new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value;
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException)
        {
            return null; // a deleted account, or the domain can't be reached
        }
    }

    public IReadOnlyList<UserProfileItem> ReadProfiles() => [.. Profiles().Select(p =>
    {
        var hive = Path.Combine(p.Path, "NTUSER.DAT");
        DateTimeOffset? used = File.Exists(hive) ? new DateTimeOffset(File.GetLastWriteTimeUtc(hive)).ToLocalTime() : null;
        return new UserProfileItem { User = p.User, Path = p.Path, LastUsed = used };
    })];

    public IReadOnlyList<DiskItem> ReadDisks() => [.. DriveInfo.GetDrives()
        .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
        .Select(d => new DiskItem
        {
            Drive = d.Name.TrimEnd('\\'),
            Label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? null : d.VolumeLabel,
            FileSystem = d.DriveFormat,
            SizeBytes = d.TotalSize,
            FreeBytes = d.TotalFreeSpace,
        })];

    public IReadOnlyList<NetworkAdapter> ReadNetwork()
    {
        var list = new List<NetworkAdapter>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }
            var ip = nic.GetIPProperties();
            var addresses = ip.UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork ||
                            (a.Address.AddressFamily == AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal))
                .OrderBy(a => a.Address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
                .Select(a => a.Address.ToString())
                .ToList();
            bool? dhcp = null;
            try
            {
                dhcp = ip.GetIPv4Properties()?.IsDhcpEnabled;
            }
            catch (NetworkInformationException)
            {
            }
            var mac = nic.GetPhysicalAddress().GetAddressBytes();
            list.Add(new NetworkAdapter
            {
                Name = nic.Name,
                Description = nic.Description,
                MacAddress = mac.Length == 6 ? string.Join("-", mac.Select(x => x.ToString("X2", CultureInfo.InvariantCulture))) : null,
                Addresses = addresses,
                Gateways = [.. ip.GatewayAddresses.Select(g => g.Address.ToString()).Where(g => g is not "0.0.0.0" and not "::")],
                DnsServers = [.. ip.DnsAddresses.Where(a => !a.IsIPv6SiteLocal).Select(a => a.ToString())],
                Dhcp = dhcp,
                SpeedMbps = nic.Speed > 0 ? nic.Speed / 1_000_000 : null,
            });
        }
        return list;
    }

    public bool? ReadSecureBoot()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
        // No key: a BIOS (not UEFI) computer, which can't have Secure Boot.
        return key?.GetValue("UEFISecureBootEnabled") is int on ? on == 1 : key is null ? false : null;
    }

    public IReadOnlyList<NamedValue> ReadRegistryValues(string path, string? valueName)
    {
        var (hive, subKey) = WindowsTargetSystem.ParseRegistryPath(path);
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var key = root.OpenSubKey(subKey);
        if (key is null)
        {
            return [];
        }
        var names = valueName is null ? key.GetValueNames() : [valueName];
        return [.. names
            .Where(n => valueName is not null || key.GetValue(n) is not null)
            .Select(n => new NamedValue(n.Length == 0 ? "(Default)" : n, Text(key.GetValue(n))))];
    }

    private static string? Text(object? value) => value switch
    {
        null => null,
        string[] multi => string.Join("; ", multi),
        byte[] bytes => Convert.ToHexString(bytes),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    public IReadOnlyList<NamedValue> ReadFile(string path)
    {
        var expanded = Environment.ExpandEnvironmentVariables(path);
        if (!File.Exists(expanded))
        {
            return [new NamedValue("Exists", "False")];
        }
        var info = new FileInfo(expanded);
        var version = FileVersionInfo.GetVersionInfo(expanded);
        return
        [
            new NamedValue("Exists", "True"),
            new NamedValue("Version", version.FileVersion is null ? null : $"{version.FileMajorPart}.{version.FileMinorPart}.{version.FileBuildPart}.{version.FilePrivatePart}"),
            new NamedValue("Product version", version.ProductVersion),
            new NamedValue("Size", info.Length.ToString(CultureInfo.InvariantCulture)),
            new NamedValue("Modified", info.LastWriteTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)),
        ];
    }

    public async Task<string> RunPowerShellAsync(string script, TimeSpan timeout, CancellationToken ct)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var ps = Path.Combine(WindowsDirectory, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        string? file = null;
        var arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}";
        if (arguments.Length > 30_000)
        {
            // Too long for a command line: run it from a file instead.
            file = Path.Combine(Path.GetTempPath(), $"OpenDeployScan-{Guid.NewGuid():N}.ps1");
            await File.WriteAllTextAsync(file, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct).ConfigureAwait(false);
            arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{file}\"";
        }
        ProcessResult r;
        try
        {
            r = await processes.RunAsync(ps, arguments, WindowsDirectory, timeout, ct).ConfigureAwait(false);
        }
        finally
        {
            if (file is not null)
            {
                File.Delete(file);
            }
        }
        if (r.TimedOut)
        {
            throw new TimeoutException($"PowerShell didn't finish within {timeout.TotalMinutes:0} minutes.");
        }
        return r.Output;
    }
}
