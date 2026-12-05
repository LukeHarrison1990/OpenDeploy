namespace OpenDeploy.Client;

// The messages the OpenDeploy Server API sends and receives (JSON, camelCase).

public sealed record ServerStatus(string Version, string Computer, string Account, string DataRoot, int RunningDeployments);

public sealed record PackageSummary(string Name, string? Version, int Steps, string? Source, string? WinGetId, string? Description, string Folder, string? Updated = null);

/// <summary>A package's contents described for display: steps and conditions as plain English.</summary>
public sealed record PackageDetail(
    string Name,
    string? Version,
    string? Description,
    string? Publisher,
    string? Source,
    string? WinGetId,
    string? Updated,
    IReadOnlyList<string> Conditions,
    IReadOnlyList<StepDetail> Steps,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> Problems);

public sealed record StepDetail(int Number, string Name, string Type, bool Enabled, string Summary, IReadOnlyList<string> Conditions);

public sealed record DirectoryQueryDto(string? SearchBase = null, string? Group = null, string? Filter = null, bool IncludeDisabled = false, bool All = false);

public sealed record TargetQuery(IReadOnlyList<string>? Computers = null, DirectoryQueryDto? ActiveDirectory = null);

public sealed record DeploymentRequest(
    string Package,
    TargetQuery Targets,
    int? ThrottleLimit = null,
    int? TimeoutMinutes = null,
    int? RebootTimeoutMinutes = null,
    bool KeepRemoteFiles = false);

public sealed record DeploymentStarted(string Id, int Targets);

public static class DeploymentStates
{
    public const string Running = "Running";
    public const string Completed = "Completed";
}

/// <summary>A deployment in a list: running, or from history.</summary>
public sealed record DeploymentSummary(
    string Id,
    string Package,
    string? PackageVersion,
    DateTimeOffset Started,
    DateTimeOffset? Finished,
    string State,
    string? RunBy,
    int Targets,
    int Done,
    int Success,
    int Warning,
    int Skipped,
    int Failed,
    int Offline);

public sealed record StepView(int Index, string Name, string Type, string Status, long? ExitCode, string? Message, string? Output, double DurationSeconds);

/// <summary>One computer in a deployment. While running, State is the live status (Copying files, Running, ...).</summary>
public sealed record TargetView(
    string Computer,
    string State,
    string? Detail,
    bool RebootRequired,
    double? DurationSeconds,
    IReadOnlyList<StepView> Steps);

public sealed record DeploymentView(DeploymentSummary Summary, IReadOnlyList<TargetView> Targets);

public sealed record ImportRequest(
    IReadOnlyList<string> Ids,
    string Architecture = "x64",
    string PreferType = "msi",
    string Locale = "en-US",
    bool VersionCheck = true);

public sealed record ImportResult(string Id, bool Ok, string? Package, string? Version, string? Error);

public sealed record UpdateView(string Name, string WinGetId, string? Current, string Latest, bool UpdateAvailable, bool Updated, string? Error);

public sealed record PopularView(string Id, string Name, string Category);

public sealed record ErrorView(string Error);
