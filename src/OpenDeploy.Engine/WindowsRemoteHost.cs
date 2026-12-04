using System.ComponentModel;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OpenDeploy.Engine;

/// <summary>
/// A real Windows computer, reached as the signed-in user: files over SMB (TCP 445)
/// and services through the Service Control Manager's RPC interface, the same way
/// PDQ Deploy and PsExec work. No WinRM, no agent.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsRemoteHost(string computerName) : IRemoteHost
{
    public string ComputerName { get; } = computerName;

    public string AdminShare => $@"\\{ComputerName}\ADMIN$";

    public async Task<bool> IsReachableAsync(CancellationToken ct)
    {
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await client.ConnectAsync(ComputerName, 445, timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    public bool Is64BitWindows() => Directory.Exists(Path.Combine(AdminShare, "SysWOW64"));

    public void CreateService(string name, string displayName, string imagePath)
    {
        using var scm = OpenManager(ScManagerConnect | ScManagerCreateService);
        var svc = CreateServiceW(scm.Handle, name, displayName, ServiceAllAccess, ServiceWin32OwnProcess, ServiceDemandStart,
            ServiceErrorIgnore, imagePath, null, 0, null, null, null);
        if (svc == 0)
        {
            throw Fail("create the runner service");
        }
        CloseServiceHandle(svc);
    }

    public void StartService(string name)
    {
        using var scm = OpenManager(ScManagerConnect);
        using var svc = OpenService(scm, name, ServiceStart);
        if (!StartServiceW(svc.Handle, 0, 0))
        {
            throw Fail("start the runner service");
        }
    }

    public RemoteServiceState QueryService(string name)
    {
        using var scm = OpenManager(ScManagerConnect);
        var h = OpenServiceW(scm.Handle, name, ServiceQueryStatus);
        if (h == 0)
        {
            if (Marshal.GetLastPInvokeError() == ErrorServiceDoesNotExist)
            {
                return RemoteServiceState.Missing;
            }
            throw Fail("check the runner service");
        }
        using var svc = new ScHandle(h);
        if (!QueryServiceStatus(svc.Handle, out var status))
        {
            throw Fail("check the runner service");
        }
        return status.CurrentState == ServiceStopped ? RemoteServiceState.Stopped : RemoteServiceState.Running;
    }

    public void RemoveService(string name)
    {
        using var scm = OpenManager(ScManagerConnect);
        var h = OpenServiceW(scm.Handle, name, ServiceStop | ServiceQueryStatus | Delete);
        if (h == 0)
        {
            return; // already gone
        }
        using var svc = new ScHandle(h);
        ControlService(svc.Handle, ServiceControlStop, out _);
        for (var i = 0; i < 30 && QueryServiceStatus(svc.Handle, out var s) && s.CurrentState != ServiceStopped; i++)
        {
            Thread.Sleep(500);
        }
        if (!DeleteService(svc.Handle) && Marshal.GetLastPInvokeError() != ErrorServiceMarkedForDelete)
        {
            throw Fail("remove the runner service");
        }
    }

    private ScHandle OpenManager(uint access)
    {
        var h = OpenSCManagerW(ComputerName, null, access);
        return h == 0 ? throw Fail("connect to the Service Control Manager") : new ScHandle(h);
    }

    private ScHandle OpenService(ScHandle scm, string name, uint access)
    {
        var h = OpenServiceW(scm.Handle, name, access);
        return h == 0 ? throw Fail("open the runner service") : new ScHandle(h);
    }

    private RemoteHostException Fail(string action)
    {
        var code = Marshal.GetLastPInvokeError();
        var advice = code switch
        {
            5 => " The account running OpenDeploy needs to be a local administrator on the computer. Non-domain computers also need LocalAccountTokenFilterPolicy set to 1.",
            1722 or 1753 => " Check the computer is on and that its firewall allows File and Printer Sharing and Remote Service Management.",
            _ => string.Empty,
        };
        return new RemoteHostException($"Couldn't {action} on {ComputerName}: {new Win32Exception(code).Message} (error {code}).{advice}");
    }

    private sealed class ScHandle(nint handle) : IDisposable
    {
        public nint Handle { get; } = handle;

        public void Dispose() => CloseServiceHandle(Handle);
    }

    private const uint ScManagerConnect = 0x0001;
    private const uint ScManagerCreateService = 0x0002;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceStart = 0x0010;
    private const uint ServiceStop = 0x0020;
    private const uint Delete = 0x10000;
    private const uint ServiceAllAccess = 0xF01FF;
    private const uint ServiceWin32OwnProcess = 0x10;
    private const uint ServiceDemandStart = 3;
    private const uint ServiceErrorIgnore = 0;
    private const uint ServiceControlStop = 1;
    private const uint ServiceStopped = 1;
    private const int ErrorServiceDoesNotExist = 1060;
    private const int ErrorServiceMarkedForDelete = 1072;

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

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenSCManagerW(string machineName, string? databaseName, uint desiredAccess);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateServiceW(nint scm, string serviceName, string displayName, uint desiredAccess, uint serviceType,
        uint startType, uint errorControl, string binaryPathName, string? loadOrderGroup, nint tagId, string? dependencies,
        string? serviceStartName, string? password);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenServiceW(nint scm, string serviceName, uint desiredAccess);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool StartServiceW(nint service, uint argCount, nint args);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryServiceStatus(nint service, out ServiceStatus status);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ControlService(nint service, uint control, out ServiceStatus status);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteService(nint service);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseServiceHandle(nint handle);
}
