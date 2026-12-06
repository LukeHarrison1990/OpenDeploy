using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenDeploy.Protocol;

/// <summary>
/// What the runner on a target computer is asked to do: job.json in the job folder.
/// Nested packages are already flattened by the engine.
/// </summary>
public sealed class Job
{
    public string RunId { get; set; } = string.Empty;
    public string PackageName { get; set; } = string.Empty;
    public string? PackageVersion { get; set; }

    /// <summary>The step to start at (0 normally; later after a restart). Package conditions are only checked at 0.</summary>
    public int StartAtStep { get; set; }

    public int StepTimeoutMinutes { get; set; } = 60;
    public List<JobCondition> Conditions { get; set; } = [];
    public List<JobStep> Steps { get; set; } = [];

    /// <summary>
    /// For a deployment of several packages: when a package fails, skip the rest of its
    /// steps and carry on with the next package (rather than stopping).
    /// </summary>
    public bool ContinueAfterFailure { get; set; }

    /// <summary>Packages (by <see cref="JobStep.Unit"/>) that already failed in an earlier pass, before a restart.</summary>
    public List<int> FailedUnits { get; set; } = [];
}

public sealed class JobStep
{
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;

    /// <summary>The package this step came from (differs from the job's package for nested steps).</summary>
    public string? Package { get; set; }

    /// <summary>Which of the deployment's packages the step belongs to, from 0 (always 0 for a single package).</summary>
    public int Unit { get; set; }

    /// <summary>Folder under the job folder holding this step's package files, e.g. "files\1".</summary>
    public string FilesRoot { get; set; } = "files\\0";

    public bool ContinueOnError { get; set; }
    public int? TimeoutMinutes { get; set; }
    public List<long> SuccessCodes { get; set; } = [0, 3010, 1641];
    public List<JobCondition> Conditions { get; set; } = [];

    public string? File { get; set; }
    public string? Parameters { get; set; }
    public string? Command { get; set; }
    public string? Script { get; set; }
    public string? Source { get; set; }
    public string? Destination { get; set; }
    public List<string> Application { get; set; } = [];
    public int? DelaySeconds { get; set; }
    public int? Seconds { get; set; }
    public string? Text { get; set; }
}

public sealed class JobCondition
{
    public string Type { get; set; } = string.Empty;
    public List<string> Value { get; set; } = [];
    public string? MinVersion { get; set; }
    public string? MaxVersion { get; set; }
    public List<string> ProductType { get; set; } = [];
    public string? NameLike { get; set; }

    /// <summary>OS: Windows release names (<see cref="WindowsReleases"/>), any of which will do.</summary>
    public List<string> Release { get; set; } = [];
    public string? State { get; set; }
    public string? Path { get; set; }
    public string? ValueName { get; set; }
    public string? CompareValue { get; set; }
    public string? Version { get; set; }
    public List<string> Name { get; set; } = [];
    public string? Script { get; set; }
}

/// <summary>progress.json: what the runner is doing now.</summary>
public sealed class RunProgress
{
    public int Step { get; set; }
    public int Total { get; set; }
    public string Name { get; set; } = string.Empty;
}

public static class RunStatus
{
    public const string Running = "Running";
    public const string Success = "Success";

    /// <summary>A step with ContinueOnError failed; the rest ran.</summary>
    public const string Warning = "Warning";

    public const string Failed = "Failed";

    /// <summary>Package conditions weren't met, so nothing ran.</summary>
    public const string Skipped = "Skipped";

    /// <summary>A Reboot step ran; the engine resumes at NextStep once the computer is back.</summary>
    public const string RebootPending = "RebootPending";

    /// <summary>Set by the engine: the computer couldn't be reached.</summary>
    public const string Offline = "Offline";

    /// <summary>Set by the engine: the deployment was cancelled.</summary>
    public const string Cancelled = "Cancelled";
}

/// <summary>results.json: what happened, written once at the end of a run.</summary>
public sealed class RunResult
{
    public string? Computer { get; set; }
    public string Status { get; set; } = RunStatus.Running;
    public DateTimeOffset StartTime { get; set; }
    public DateTimeOffset? EndTime { get; set; }
    public bool RebootRequired { get; set; }
    public int? NextStep { get; set; }
    public string? Error { get; set; }
    public List<StepResult> Steps { get; set; } = [];

    /// <summary>Packages (by unit) that have failed so far, including any from before a restart.</summary>
    public List<int> FailedUnits { get; set; } = [];

    /// <summary>What went wrong with each package that failed in this pass, e.g. "Step 1 'Install' of Chrome failed: exit code 1603".</summary>
    public List<string> PackageErrors { get; set; } = [];

    /// <summary>One line for several package failures: "2 packages failed. ... ...".</summary>
    public static string Describe(IReadOnlyList<string> errors) =>
        errors.Count == 1 ? errors[0] : $"{errors.Count} packages failed. {string.Join(" ", errors.Select(e => e.TrimEnd('.') + "."))}";
}

public static class StepStatus
{
    public const string Success = "Success";
    public const string Failed = "Failed";
    public const string Skipped = "Skipped";
}

public sealed class StepResult
{
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>The package the step came from.</summary>
    public string? Package { get; set; }

    public string Type { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public long? ExitCode { get; set; }
    public string? Message { get; set; }
    public string? Output { get; set; }
    public DateTimeOffset StartTime { get; set; }
    public double DurationSeconds { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Job))]
[JsonSerializable(typeof(RunProgress))]
[JsonSerializable(typeof(RunResult))]
public sealed partial class ProtocolJson : JsonSerializerContext
{
    public static string Serialize(Job job) => JsonSerializer.Serialize(job, Default.Job);
    public static string Serialize(RunProgress progress) => JsonSerializer.Serialize(progress, Default.RunProgress);
    public static string Serialize(RunResult result) => JsonSerializer.Serialize(result, Default.RunResult);

    public static Job ReadJob(string json) => JsonSerializer.Deserialize(json, Default.Job) ?? throw new InvalidDataException("job.json is empty.");
    public static RunProgress? ReadProgress(string json) => JsonSerializer.Deserialize(json, Default.RunProgress);
    public static RunResult? ReadResult(string json) => JsonSerializer.Deserialize(json, Default.RunResult);
}

/// <summary>Names of the files in a job folder.</summary>
public static class JobFiles
{
    public const string Job = "job.json";
    public const string Progress = "progress.json";
    public const string Results = "results.json";
    public const string Log = "agent.log";
    public const string Runner = "ODRunner.exe";
}
