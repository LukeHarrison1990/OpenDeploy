using OpenDeploy.Protocol;

namespace OpenDeploy.Client;

// The inventory's part of the API (under /api/inventory).

/// <summary>
/// A computer in the inventory. Activity is Queued or Scanning while a scan is waiting or
/// running. Facts come from the last scan (null if never scanned). Outdated: how many of its
/// programs are older than the packages that install them.
/// </summary>
public sealed record ComputerView(
    string Name,
    bool? Online,
    DateTimeOffset? LastSeen,
    DateTimeOffset? LastScan,
    DateTimeOffset? LastAttempt,
    string? ScanStatus,
    string? ScanMessage,
    string? Activity,
    string? Source,
    DateTimeOffset Added,
    string? Notes,
    ComputerFacts? Facts,
    int Outdated = 0);

/// <summary>Everything about one computer: its last full scan, recent changes and the collections it's in.</summary>
public sealed record ComputerDetailView(
    ComputerView Computer,
    InventoryReport? Report,
    IReadOnlyList<ChangeView> Changes,
    IReadOnlyList<string> Collections,
    IReadOnlyList<OutdatedView>? Outdated = null);

/// <summary>A program older than the version its package installs.</summary>
public sealed record OutdatedView(string Program, string? Installed, string? User, string Package, string PackageVersion);

/// <summary>
/// A package that would update computers: the programs it covers, its version, and the computers
/// with an older version installed.
/// </summary>
public sealed record UpdateNeededView(string Package, string PackageVersion, IReadOnlyList<string> Programs, IReadOnlyList<OutdatedComputerView> Computers);

public sealed record OutdatedComputerView(string Computer, string Program, string? Installed, bool? Online);

public sealed record ChangeView(string Computer, DateTimeOffset Time, string Kind, string Item, string? Detail);

/// <summary>Adds computers by name; Scan queues a scan of the new ones straight away.</summary>
public sealed record AddComputersRequest(IReadOnlyList<string> Computers, bool Scan = true, string? Source = null);

public sealed record AddComputersResult(IReadOnlyList<string> Added, IReadOnlyList<string> AlreadyThere);

/// <summary>Some computers, for scanning, removing or waking.</summary>
public sealed record ComputersRequest(IReadOnlyList<string> Computers);

public sealed record NotesRequest(string? Notes);

/// <summary>Scans queued. Unknown: names that aren't in the inventory.</summary>
public sealed record ScanQueued(int Queued, IReadOnlyList<string> Unknown);

/// <summary>Wake-on-LAN sent. NoAddress: computers whose network card isn't known yet (never scanned).</summary>
public sealed record WakeResult(IReadOnlyList<string> Sent, IReadOnlyList<string> NoAddress);

/// <summary>A collection, how many computers are in it now, and why it couldn't be worked out (Problem).</summary>
public sealed record CollectionView(CollectionDefinition Definition, int Count, string? Problem);

/// <summary>Who a collection being edited would hold, and anything wrong with its rules.</summary>
public sealed record CollectionPreview(IReadOnlyList<string> Computers, IReadOnlyList<string> Problems);

/// <summary>A field collection rules can test, with the operators it offers.</summary>
public sealed record FieldView(string Name, string Label, string Category, string Type, string? Unit, IReadOnlyList<OperatorView> Operators);

public sealed record OperatorView(string Name, string Label, bool TakesValue);

/// <summary>The inventory at a glance, and what the server is doing.</summary>
public sealed record InventoryStatus(
    int Computers,
    int Online,
    int Offline,
    int Queued,
    int Scanning,
    DateTimeOffset? LastCheck,
    DateTimeOffset? LastSync,
    string? SyncProblem,
    bool CanScan);

/// <summary>
/// A program across the inventory. Package: the package that installs it (if one checks versions);
/// Outdated: how many computers have an older version than the package's.
/// </summary>
public sealed record SoftwareView(string Name, string? Publisher, int Computers, IReadOnlyList<string> Versions,
    string? Package = null, string? PackageVersion = null, int Outdated = 0);

public sealed record SoftwareInstallView(string Computer, string Name, string? Version, string? User);

/// <summary>What looking in Active Directory did.</summary>
public sealed record SyncResult(IReadOnlyList<string> Added, IReadOnlyList<string> Removed, IReadOnlyList<string> Problems);
