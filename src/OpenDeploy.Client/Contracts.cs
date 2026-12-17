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

/// <summary>Computers by name, from Active Directory, and in inventory collections (by ID or name), all together.</summary>
public sealed record TargetQuery(IReadOnlyList<string>? Computers = null, DirectoryQueryDto? ActiveDirectory = null, IReadOnlyList<string>? Collections = null);

/// <summary>
/// Starts a deployment of one package (Package), several in order (Packages), or a folder
/// (Group: everything in it, top to bottom). With several packages, ContinueAfterFailure (the
/// default) carries on with the next package when one fails on a computer; a folder uses its own setting.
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

/// <summary>A package as the editor needs it: its package.yaml text and its files.</summary>
public sealed record PackageSource(string Name, string Yaml, IReadOnlyList<PackageFileView> Files, IReadOnlyList<string> Problems);

/// <param name="Path">Relative to the package's files folder.</param>
public sealed record PackageFileView(string Path, long Size);

/// <summary>Saves a package from the editor. OldName is the package's name before editing (null for a new one).</summary>
public sealed record PackageSaveRequest(string Yaml, string? OldName);

public sealed record PackageSaved(string Name, IReadOnlyList<string> Problems);

public sealed record PackageCopyRequest(string NewName);

/// <summary>
/// A folder of packages (a "group" in the API, as in older versions). Each package is in one
/// folder at most. Parent: the folder it's in, or null at the top level. Deploying it deploys
/// its folders, then its packages, in order.
/// </summary>
public sealed record GroupView(string Name, string? Description, IReadOnlyList<string> Packages, bool ContinueAfterFailure, IReadOnlyList<string> Problems, string? Parent = null);

/// <summary>Saves a folder; OldName renames an existing one. Its packages leave any other folder.</summary>
public sealed record GroupSave(string Name, string? Description, IReadOnlyList<string> Packages, bool ContinueAfterFailure, string? OldName = null, string? Parent = null);

/// <summary>
/// Moves packages and folders into a folder (Folder null: the top level). Packages go before
/// Before, a package already in that folder, or at the end.
/// </summary>
public sealed record FolderMove(IReadOnlyList<string> Packages, IReadOnlyList<string> Folders, string? Folder, string? Before = null);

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

/// <summary>
/// Packages in WinGet matching a search, best first. Total: how many matched (only the best are
/// listed). Available: how many packages the index holds. Problem: why it couldn't be searched.
/// </summary>
public sealed record LibrarySearchResult(IReadOnlyList<LibraryItemView> Items, int Total, int Available, DateTimeOffset? IndexDate, string? Problem);

/// <summary>A WinGet package in search results. Category: its category in the popular list, if it's there.</summary>
public sealed record LibraryItemView(string Id, string Name, string Version, string? Category);

/// <summary>What importing a WinGet package would give: the installer it would use, or why it can't be deployed (Problem).</summary>
public sealed record LibraryDetailsView(string Id, string Name, string Version, string? Publisher, string? Description, string? Installer, string? Problem);

public sealed record ErrorView(string Error);

/// <summary>
/// PDQ Deploy exports (the XML text of each file) to preview or import.
/// IfExists: Skip, Replace or KeepBoth. Only: the packages to import (null for all).
/// </summary>
public sealed record PdqImportRequest(
    IReadOnlyList<string> Exports,
    string? Repository,
    IReadOnlyList<string>? Only = null,
    bool CopyFiles = false,
    string IfExists = "Skip",
    bool MakeGroups = true);

/// <summary>What a PDQ import would bring in.</summary>
public sealed record ImportPreview(IReadOnlyList<ImportPreviewPackage> Packages, IReadOnlyList<ImportPreviewGroup> Groups, IReadOnlyList<string> Ignored);

/// <param name="Exists">There's already a package here with this name.</param>
/// <param name="Adjusted">Changed so it works the same way here: nothing to do.</param>
/// <param name="Check">Couldn't be carried over exactly: worth a look after importing.</param>
/// <param name="MissingFiles">Installers the server can't reach (as its own account).</param>
public sealed record ImportPreviewPackage(
    string Name, string? Folder, IReadOnlyList<string> Steps, bool Exists,
    IReadOnlyList<string> Adjusted, IReadOnlyList<string> Check, IReadOnlyList<string> MissingFiles);

public sealed record ImportPreviewGroup(string Name, IReadOnlyList<string> Packages, bool Exists);

/// <summary>What an import did.</summary>
public sealed record ImportSummary(IReadOnlyList<string> Imported, IReadOnlyList<string> Skipped, IReadOnlyList<string> Groups, IReadOnlyList<string> Problems);

/// <summary>Packages and groups to export. Groups bring their packages; IncludeFiles puts installers in the export.</summary>
public sealed record ExportRequest(IReadOnlyList<string> Packages, IReadOnlyList<string> Groups, bool IncludeFiles = true);

/// <summary>An export uploaded for importing: Id identifies it for <see cref="ArchiveImportRequest"/>.</summary>
public sealed record ArchiveUploaded(string Id, ImportPreview Preview, bool IncludesFiles);

public sealed record ArchiveImportRequest(string Id, IReadOnlyList<string>? Only = null, string IfExists = "Skip", bool MakeGroups = true, bool CopyFiles = false);
