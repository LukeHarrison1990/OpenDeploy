namespace OpenDeploy.Engine;

public enum RemoteServiceState
{
    Missing,
    Stopped,
    Running,
}

/// <summary>
/// One target computer, as the engine reaches it: a reachability check, its
/// ADMIN$ share as a folder path, and its Service Control Manager.
/// </summary>
public interface IRemoteHost
{
    string ComputerName { get; }

    /// <summary>\\COMPUTER\ADMIN$, the target's Windows folder as a path the console can read and write.</summary>
    string AdminShare { get; }

    Task<bool> IsReachableAsync(CancellationToken ct);

    /// <summary>True when Windows on the target is 64-bit (x64, or arm64 running the x64 runner).</summary>
    bool Is64BitWindows();

    /// <summary>Creates a service that runs as LocalSystem. The path may use %SystemRoot%.</summary>
    void CreateService(string name, string displayName, string imagePath);

    void StartService(string name);

    RemoteServiceState QueryService(string name);

    /// <summary>Stops the service if it's running and deletes it. Does nothing if it doesn't exist.</summary>
    void RemoveService(string name);
}

/// <summary>A failure talking to a target, with advice on what to check.</summary>
public sealed class RemoteHostException(string message, Exception? inner = null) : Exception(message, inner);
