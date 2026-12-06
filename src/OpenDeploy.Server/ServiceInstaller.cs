using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace OpenDeploy.Server;

/// <summary>
/// Installs and removes the OpenDeploy Windows service. The service runs as an
/// account you choose, which needs local admin rights on the computers it deploys
/// to; it's given the "Log on as a service" right here, as services.msc would.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class ServiceInstaller
{
    public const string ServiceName = "OpenDeploy";
    private const string DisplayName = "OpenDeploy Server";
    private const string Description = "Deploys software packages to computers on the network. Serves the OpenDeploy Console.";

    public static void Install(string exePath, string? account, string? password)
    {
        if (account is not null)
        {
            GrantLogonAsService(account);
        }
        var scm = OpenSCManagerW(null, null, ScManagerAllAccess);
        if (scm == 0)
        {
            throw Fail("open the Service Control Manager (run as administrator)");
        }
        try
        {
            var svc = CreateServiceW(scm, ServiceName, DisplayName, ServiceAllAccess, ServiceWin32OwnProcess, ServiceAutoStart,
                ServiceErrorNormal, $"\"{exePath}\"", null, 0, null, account, account is null ? null : password);
            if (svc == 0)
            {
                throw Fail("create the OpenDeploy service");
            }
            try
            {
                var description = new ServiceDescription { Description = Marshal.StringToHGlobalUni(Description) };
                try
                {
                    ChangeServiceConfig2W(svc, ServiceConfigDescription, ref description);
                }
                finally
                {
                    Marshal.FreeHGlobal(description.Description);
                }
                if (!StartServiceW(svc, 0, 0))
                {
                    throw Fail("start the OpenDeploy service (check the account name and password)");
                }
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public static void Uninstall()
    {
        var scm = OpenSCManagerW(null, null, ScManagerAllAccess);
        if (scm == 0)
        {
            throw Fail("open the Service Control Manager (run as administrator)");
        }
        try
        {
            var svc = OpenServiceW(scm, ServiceName, ServiceAllAccess);
            if (svc == 0)
            {
                return;
            }
            try
            {
                ControlService(svc, ServiceControlStop, out _);
                for (var i = 0; i < 60 && QueryServiceStatus(svc, out var s) && s.CurrentState != ServiceStopped; i++)
                {
                    Thread.Sleep(500);
                }
                if (!DeleteService(svc))
                {
                    throw Fail("remove the OpenDeploy service");
                }
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    /// <summary>
    /// Finds an account or group in Windows or Active Directory and returns its full
    /// DOMAIN\name form. Accepts DOMAIN\name, name@domain and .\name (this computer).
    /// </summary>
    public static string ResolveAccount(string account, string role = "account")
    {
        var name = account.StartsWith(@".\", StringComparison.Ordinal) ? Environment.MachineName + account[1..] : account;
        try
        {
            var sid = (SecurityIdentifier)new NTAccount(name).Translate(typeof(SecurityIdentifier));
            return ((NTAccount)sid.Translate(typeof(NTAccount))).Value;
        }
        catch (IdentityNotMappedException)
        {
            var domain = Environment.UserDomainName;
            throw new InvalidOperationException(
                $"Couldn't find the {role} '{account}' in Windows or Active Directory. Check that it exists and is spelt correctly. " +
                $"Use the domain's short name, as 'whoami' shows it (e.g. {domain}\\{(role == "account" ? "svc-opendeploy" : "IT Team")}), " +
                $"or the name@domain form.");
        }
        catch (SystemException ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException($"Couldn't look up the {role} '{account}': {ex.Message} Is this computer able to reach a domain controller?", ex);
        }
    }

    /// <summary>Checks the password by asking Windows to sign the account in (a network logon, so nothing is cached).</summary>
    public static void CheckPassword(string account, string password)
    {
        var slash = account.IndexOf('\\', StringComparison.Ordinal);
        var domain = slash > 0 ? account[..slash] : null;
        var user = slash > 0 ? account[(slash + 1)..] : account;
        if (LogonUserW(user, domain, password, Logon32LogonNetwork, Logon32ProviderDefault, out var token))
        {
            CloseHandle(token);
            return;
        }
        var code = Marshal.GetLastPInvokeError();
        var reason = code switch
        {
            1385 => null, // Correct password; the account just isn't allowed network logons here, which the service doesn't need.
            1326 => "the password is wrong",
            1327 => "the account has a restriction (e.g. allowed workstations) that stops it signing in here",
            1328 => "the account isn't allowed to sign in at this time of day",
            1330 => "the password has expired",
            1331 => "the account is disabled",
            1793 => "the account has expired",
            1909 => "the account is locked out",
            _ => new Win32Exception(code).Message,
        };
        if (reason is not null)
        {
            throw new InvalidOperationException($"Couldn't sign in as {account}: {reason}. Nothing was installed.");
        }
    }

    internal static void GrantLogonAsService(string account)
    {
        var sid = (SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier));
        var sidBytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(sidBytes, 0);

        var attributes = default(LsaObjectAttributes);
        var status = LsaOpenPolicy(0, ref attributes, PolicyCreateAccount | PolicyLookupNames, out var policy);
        if (status != 0)
        {
            throw new Win32Exception(LsaNtStatusToWinError(status), "Couldn't open the local security policy");
        }
        var right = Marshal.StringToHGlobalUni("SeServiceLogonRight");
        try
        {
            var unicode = new LsaUnicodeString { Length = (ushort)(19 * 2), MaximumLength = (ushort)(20 * 2), Buffer = right };
            status = LsaAddAccountRights(policy, sidBytes, ref unicode, 1);
            if (status != 0)
            {
                throw new Win32Exception(LsaNtStatusToWinError(status), $"Couldn't give {account} the right to log on as a service");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(right);
            _ = LsaClose(policy);
        }
    }

    private static Win32Exception Fail(string action)
    {
        var code = Marshal.GetLastPInvokeError();
        return new Win32Exception(code, $"Couldn't {action}: {new Win32Exception(code).Message}");
    }

    private const uint ScManagerAllAccess = 0xF003F;
    private const uint ServiceAllAccess = 0xF01FF;
    private const uint ServiceWin32OwnProcess = 0x10;
    private const uint ServiceAutoStart = 2;
    private const uint ServiceErrorNormal = 1;
    private const uint ServiceConfigDescription = 1;
    private const uint ServiceControlStop = 1;
    private const uint ServiceStopped = 1;
    private const uint PolicyCreateAccount = 0x10;
    private const uint PolicyLookupNames = 0x800;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceDescription
    {
        public nint Description;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LsaObjectAttributes
    {
        public uint Length;
        public nint RootDirectory;
        public nint ObjectName;
        public uint Attributes;
        public nint SecurityDescriptor;
        public nint SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LsaUnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public nint Buffer;
    }

    private const int Logon32LogonNetwork = 3;
    private const int Logon32ProviderDefault = 0;

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LogonUserW(string user, string? domain, string password, int logonType, int logonProvider, out nint token);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateServiceW(nint scm, string serviceName, string displayName, uint desiredAccess, uint serviceType,
        uint startType, uint errorControl, string binaryPathName, string? loadOrderGroup, nint tagId, string? dependencies,
        string? serviceStartName, string? password);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenServiceW(nint scm, string serviceName, uint desiredAccess);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ChangeServiceConfig2W(nint service, uint infoLevel, ref ServiceDescription info);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool StartServiceW(nint service, uint argCount, nint args);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ControlService(nint service, uint control, out ServiceStatus status);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryServiceStatus(nint service, out ServiceStatus status);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteService(nint service);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseServiceHandle(nint handle);

    [LibraryImport("advapi32.dll")]
    private static partial uint LsaOpenPolicy(nint systemName, ref LsaObjectAttributes attributes, uint access, out nint policy);

    [LibraryImport("advapi32.dll")]
    private static partial uint LsaAddAccountRights(nint policy, byte[] accountSid, ref LsaUnicodeString rights, uint count);

    [LibraryImport("advapi32.dll")]
    private static partial uint LsaClose(nint policy);

    [LibraryImport("advapi32.dll")]
    private static partial int LsaNtStatusToWinError(uint status);
}
