namespace OpenDeploy.Agent;

/// <summary>An entry in Programs and Features.</summary>
public sealed record InstalledApp(
    string KeyName,
    string DisplayName,
    string? DisplayVersion,
    string? UninstallString,
    string? QuietUninstallString,
    bool WindowsInstaller);

public sealed record OsInfo(string Version, string Caption, string ProductType);

public sealed record RegistryLookup(bool KeyExists, bool ValueExists, string? Value);

/// <summary>What the agent needs to know about, and do to, the computer it runs on.</summary>
public interface ITargetSystem
{
    /// <summary>x64, x86 or arm64.</summary>
    string Architecture { get; }

    OsInfo Os { get; }

    /// <summary>The Windows folder, e.g. C:\Windows. Tools such as msiexec are found under System32.</summary>
    string WindowsDirectory { get; }

    bool IsUserLoggedOn();

    IReadOnlyList<InstalledApp> GetInstalledApps();

    bool FileExists(string path);

    /// <summary>The file's version as major.minor.build.revision, or null if it has none.</summary>
    string? GetFileVersion(string path);

    RegistryLookup ReadRegistry(string path, string? valueName);

    string ExpandEnvironment(string text);

    void Restart(int delaySeconds, string message);
}

public sealed record ProcessResult(long ExitCode, string Output, bool TimedOut);

public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(string fileName, string arguments, string workingDirectory, TimeSpan timeout, CancellationToken ct);
}
