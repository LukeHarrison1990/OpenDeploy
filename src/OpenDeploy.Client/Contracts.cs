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

/// <summary>Something in Active Directory: a domain, OU, container, group or computer.</summary>
/// <param name="Kind">Domain, OU, Container, Group or Computer.</param>
public sealed record DirectoryItemView(string Name, string DistinguishedName, string Kind, string? DnsName, bool Disabled, bool HasChildren);

public sealed record DirectoryRef(string DistinguishedName, string Kind);

/// <summary>Turns OUs, groups and computers into the computer names they stand for.</summary>
public sealed record DirectoryComputersRequest(IReadOnlyList<DirectoryRef> Items, bool IncludeDisabled = false);

public sealed record TargetQuery(IReadOnlyList<string>? Computers = null, DirectoryQueryDto? ActiveDirectory = null);

/// <summary>
/// Starts a deployment of one package (Package), several in order (Packages), or a saved
/// group (Group). With several packages, ContinueAfterFailure (the default) carries on with
/// the next package when one fails on a computer; a group uses its own setting.
/// </summary>
public sealed record DeploymentRequest(
    string? Package,
    TargetQuery Targets,
    int? ThrottleLimit = null,
    int? TimeoutMinutes = null,
    int? RebootTimeoutMinutes = null,
    bool KeepRemoteFiles = false,
    IReadOnlyList<string>? Packages = null,
    string? Group = null,
    bool ContinueAfterFailure = true);

/// <summary>A saved group of packages deployed together, in order.</summary>
public sealed record GroupView(string Name, string? Description, IReadOnlyList<string> Packages, bool ContinueAfterFailure, IReadOnlyList<string> Problems);

/// <summary>Saves a group; OldName renames an existing one.</summary>
public sealed record GroupSave(string Name, string? Description, IReadOnlyList<string> Packages, bool ContinueAfterFailure, string? OldName = null);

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
    int Offline,
    IReadOnlyList<string>? Packages = null);

public sealed record StepView(int Index, string Name, string Type, string Status, long? ExitCode, string? Message, string? Output, double DurationSeconds, string? Package = null);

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
