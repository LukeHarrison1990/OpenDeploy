using OpenDeploy.Protocol;

namespace OpenDeploy.Engine;

public sealed record DeploymentOptions
{
    /// <summary>How many computers to work on at once.</summary>
    public int ThrottleLimit { get; init; } = 8;

    /// <summary>Time allowed per computer (0 = the package's setting, or 120 minutes).</summary>
    public int TimeoutMinutes { get; init; }

    /// <summary>How long to wait for a computer to come back after a restart.</summary>
    public int RebootTimeoutMinutes { get; init; } = 20;

    public int MaxReboots { get; init; } = 3;

    /// <summary>Leave the job folder on each computer, for troubleshooting.</summary>
    public bool KeepRemoteFiles { get; init; }

    /// <summary>The deployment's ID, if the caller needs to know it up front. Default: a new one.</summary>
    public string? RunId { get; init; }
}

/// <summary>Polling and waiting intervals. Tests shorten these.</summary>
public sealed record EngineTimings
{
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long a stopped runner service may go without results before it counts as failed.</summary>
    public TimeSpan StoppedGrace { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan GoDownTimeout { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan OfflinePollInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Extra wait after a restarted computer answers, for its services to start.</summary>
    public TimeSpan SettleDelay { get; init; } = TimeSpan.FromSeconds(60);
}

/// <summary>The runner executables to copy to targets, by Windows bitness.</summary>
public sealed record RunnerFiles(string X64, string X86)
{
    /// <summary>
    /// Looks for runners\win-x64\ODRunner.exe and runners\win-x86\ODRunner.exe next
    /// to the program, which is where build.ps1 and the release put them.
    /// </summary>
    public static RunnerFiles? Find(string baseDirectory)
    {
        var x64 = Path.Combine(baseDirectory, "runners", "win-x64", JobFiles.Runner);
        var x86 = Path.Combine(baseDirectory, "runners", "win-x86", JobFiles.Runner);
        return File.Exists(x64) ? new RunnerFiles(x64, File.Exists(x86) ? x86 : x64) : null;
    }
}

/// <summary>A change on one computer while a deployment runs.</summary>
public sealed record TargetUpdate(string Computer, string State, string? Detail = null)
{
    public bool IsFinished => State is RunStatus.Success or RunStatus.Warning or RunStatus.Skipped or RunStatus.Failed or RunStatus.Offline or RunStatus.Cancelled;
}

/// <summary>The outcome on one computer. Matches the history format of the PowerShell prototype.</summary>
public sealed class TargetResult
{
    public string Computer { get; set; } = string.Empty;
    public string Status { get; set; } = RunStatus.Failed;
    public string? Message { get; set; }
    public bool RebootRequired { get; set; }
    public DateTimeOffset StartTime { get; set; }
    public DateTimeOffset EndTime { get; set; }
    public double DurationSeconds { get; set; }
    public List<StepResult> Steps { get; set; } = [];
}

/// <summary>One deployment and its results on every computer: one file in the History folder.</summary>
public sealed class DeploymentRecord
{
    public string Id { get; set; } = string.Empty;
    /// <summary>The package's name; for several packages, their group's name or the names joined.</summary>
    public string Package { get; set; } = string.Empty;

    /// <summary>The packages deployed, in order (just one usually).</summary>
    public List<string> Packages { get; set; } = [];

    public string? PackageVersion { get; set; }
    public DateTimeOffset Started { get; set; }
    public DateTimeOffset Finished { get; set; }
    public string? RunBy { get; set; }
    public string? Console { get; set; }
    public int Targets { get; set; }
    public int Success { get; set; }
    public int Warning { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public int Offline { get; set; }
    public List<TargetResult> Results { get; set; } = [];
}
