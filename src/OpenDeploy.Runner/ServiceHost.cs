using System.Runtime.InteropServices;

namespace OpenDeploy.Runner;

/// <summary>
/// The minimum needed to run as a Windows service, using the Service Control
/// Manager directly rather than a library, so the runner stays a small native exe.
/// </summary>
internal static unsafe partial class ServiceHost
{
    private const uint ServiceWin32OwnProcess = 0x10;
    private const uint ServiceStopped = 1;
    private const uint ServiceStartPending = 2;
    private const uint ServiceStopPending = 3;
    private const uint ServiceRunning = 4;
    private const uint ServiceAcceptStop = 1;
    private const uint ServiceAcceptShutdown = 4;
    private const uint ControlStop = 1;
    private const uint ControlInterrogate = 4;
    private const uint ControlShutdown = 5;
    private const int ErrorFailedServiceControllerConnect = 1063;

    private static Func<CancellationToken, Task<int>>? _work;
    private static readonly CancellationTokenSource Stop = new();
    private static nint _statusHandle;
    private static ServiceStatus _status;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceTableEntry
    {
        public nint ServiceName;
        public nint ServiceProc;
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

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool StartServiceCtrlDispatcherW(ServiceTableEntry* table);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint RegisterServiceCtrlHandlerExW(string serviceName, delegate* unmanaged<uint, uint, nint, nint, uint> handler, nint context);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetServiceStatus(nint handle, ServiceStatus* status);

    /// <summary>
    /// Hands control to the Service Control Manager, which calls back into the work.
    /// Returns false if the process wasn't started as a service.
    /// </summary>
    public static bool TryRun(Func<CancellationToken, Task<int>> work)
    {
        _work = work;
        var name = Marshal.StringToHGlobalUni(string.Empty);
        try
        {
            var table = stackalloc ServiceTableEntry[2];
            table[0] = new ServiceTableEntry { ServiceName = name, ServiceProc = (nint)(delegate* unmanaged<uint, nint*, void>)&ServiceMain };
            table[1] = default;
            if (StartServiceCtrlDispatcherW(table))
            {
                return true;
            }
            if (Marshal.GetLastPInvokeError() == ErrorFailedServiceControllerConnect)
            {
                return false;
            }
            throw new InvalidOperationException($"The service dispatcher failed (error {Marshal.GetLastPInvokeError()}).");
        }
        finally
        {
            Marshal.FreeHGlobal(name);
        }
    }

    [UnmanagedCallersOnly]
    private static void ServiceMain(uint argc, nint* argv)
    {
        _statusHandle = RegisterServiceCtrlHandlerExW(string.Empty, &Handler, 0);
        if (_statusHandle == 0)
        {
            return;
        }
        Report(ServiceStartPending, waitHintMs: 10_000);
        Report(ServiceRunning);
        var exitCode = 0;
        try
        {
            exitCode = _work!(Stop.Token).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            exitCode = 1;
        }
        _status.Win32ExitCode = 0;
        _status.ServiceSpecificExitCode = (uint)exitCode;
        Report(ServiceStopped);
    }

    [UnmanagedCallersOnly]
    private static uint Handler(uint control, uint eventType, nint eventData, nint context)
    {
        switch (control)
        {
            case ControlStop or ControlShutdown:
                Report(ServiceStopPending, waitHintMs: 30_000);
                Stop.Cancel();
                return 0;
            case ControlInterrogate:
                return 0;
            default:
                return 120; // ERROR_CALL_NOT_IMPLEMENTED
        }
    }

    private static void Report(uint state, uint waitHintMs = 0)
    {
        _status.ServiceType = ServiceWin32OwnProcess;
        _status.CurrentState = state;
        _status.ControlsAccepted = state == ServiceRunning ? ServiceAcceptStop | ServiceAcceptShutdown : 0;
        _status.WaitHint = waitHintMs;
        _status.CheckPoint = state is ServiceRunning or ServiceStopped ? 0 : _status.CheckPoint + 1;
        fixed (ServiceStatus* s = &_status)
        {
            SetServiceStatus(_statusHandle, s);
        }
    }
}
