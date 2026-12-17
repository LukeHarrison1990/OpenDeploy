using System.Collections.Concurrent;
using System.Threading.Channels;
using OpenDeploy.Client;
using OpenDeploy.Core.Inventory;
using OpenDeploy.Core.Packages;
using OpenDeploy.Engine;
using OpenDeploy.Protocol;

namespace OpenDeploy.Server;

/// <summary>How often the inventory's background work looks for something to do. Tests shorten these.</summary>
public sealed record InventoryTimings
{
    /// <summary>How often to look for checks, scans and syncs that are due.</summary>
    public TimeSpan Tick { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>After a failed scan, how long to wait before trying the computer again (sooner if it comes online).</summary>
    public TimeSpan RetryAfter { get; init; } = TimeSpan.FromHours(1);

    /// <summary>How many computers to check for being online at once.</summary>
    public int CheckParallelism { get; init; } = 32;
}

/// <summary>
/// Keeps the inventory up to date in the background: checks which computers are online, scans
/// each when its scan is due (and as soon as it comes back online), adds computers from Active
/// Directory, and trims old history. Scans asked for in the console or on the command line go
/// through the same queue, a few at a time.
/// </summary>
public sealed partial class InventoryService : BackgroundService
{
    private const string SettingsKey = "inventory";

    private readonly InventoryDatabase _db;
    private readonly InventoryScanner? _scanner;
    private readonly PackageRepository _packages;
    private readonly IDirectoryLookup? _directory;
    private readonly IWakeOnLan _wake;
    private readonly ILogger<InventoryService> _log;
    private readonly TimeProvider _time;
    private readonly InventoryTimings _timings;

    private readonly Channel<string> _queue = Channel.CreateUnbounded<string>();
    private readonly ConcurrentDictionary<string, string> _activity = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _slotFreed = new(0);
    private readonly SemaphoreSlim _nudge = new(0);
    private readonly Lock _settingsLock = new();
    private InventorySettings _settings;
    private int _running;
    private DateTimeOffset _lastCheck = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSyncTry = DateTimeOffset.MinValue;
    private DateTimeOffset _lastPrune = DateTimeOffset.MinValue;

    public InventoryService(InventoryDatabase db, InventoryScanner? scanner, PackageRepository packages, IDirectoryLookup? directory,
        IWakeOnLan wake, ILogger<InventoryService> log, TimeProvider? time = null, InventoryTimings? timings = null)
    {
        _db = db;
        _scanner = scanner;
        _packages = packages;
        _directory = directory;
        _wake = wake;
        _log = log;
        _time = time ?? TimeProvider.System;
        _timings = timings ?? new InventoryTimings();
        _settings = db.GetSetting<InventorySettings>(SettingsKey) ?? new InventorySettings();
    }

    public InventoryDatabase Database => _db;

    public DateTimeOffset? LastCheck { get; private set; }

    public DateTimeOffset? LastSync { get; private set; }

    public string? SyncProblem { get; private set; }

    public InventorySettings Settings
    {
        get
        {
            lock (_settingsLock)
            {
                return _settings;
            }
        }
    }

    public void SaveSettings(InventorySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.HeartbeatMinutes = Math.Clamp(settings.HeartbeatMinutes, 0, 24 * 60);
        settings.ScanEveryHours = Math.Clamp(settings.ScanEveryHours, 0, 24 * 90);
        settings.ThrottleLimit = Math.Clamp(settings.ThrottleLimit, 1, 64);
        settings.ScanTimeoutMinutes = Math.Clamp(settings.ScanTimeoutMinutes, 1, 120);
        settings.KeepChangesDays = Math.Clamp(settings.KeepChangesDays, 7, 3650);
        settings.SyncEveryHours = Math.Clamp(settings.SyncEveryHours, 0, 24 * 30);
        settings.Scanners = [.. settings.Scanners.Select(s => Scanners.All.FirstOrDefault(a => a.Equals(s, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"'{s}' isn't a scanner. Use {string.Join(", ", Scanners.All)}.")).Distinct()];
        foreach (var c in settings.CustomScanners)
        {
            if (string.IsNullOrWhiteSpace(c.Name))
            {
                throw new ArgumentException("Give each custom scanner a name.");
            }
            c.Type = CustomScannerTypes.All.FirstOrDefault(t => t.Equals(c.Type, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"'{c.Type}' isn't a kind of custom scanner. Use Registry, File or PowerShell.");
            var missing = c.Type switch
            {
                CustomScannerTypes.PowerShell when string.IsNullOrWhiteSpace(c.Script) => "a script",
                CustomScannerTypes.Registry or CustomScannerTypes.File when string.IsNullOrWhiteSpace(c.Path) =>
                    c.Type == CustomScannerTypes.File ? "a file path" : "a registry key",
                _ => null,
            };
            if (missing is not null)
            {
                throw new ArgumentException($"The custom scanner '{c.Name}' needs {missing}.");
            }
        }
        if (settings.CustomScanners.GroupBy(c => c.Name.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } dup)
        {
            throw new ArgumentException($"There are two custom scanners called '{dup.Key}'.");
        }
        _db.SetSetting(SettingsKey, settings);
        lock (_settingsLock)
        {
            _settings = settings;
        }
        _lastSyncTry = DateTimeOffset.MinValue; // look in Active Directory with the new settings
        _nudge.Release();
    }

    public InventoryStatus Status()
    {
        var computers = _db.Computers();
        return new InventoryStatus(
            computers.Count,
            computers.Count(c => c.Online == true),
            computers.Count(c => c.Online == false),
            _activity.Values.Count(v => v == Activities.Queued),
            _activity.Values.Count(v => v == Activities.Scanning),
            LastCheck, LastSync, SyncProblem, _scanner is not null);
    }

    public static class Activities
    {
        public const string Queued = "Queued";
        public const string Scanning = "Scanning";
    }

    public string? ActivityOf(string computer) => _activity.GetValueOrDefault(computer);

    public ComputerView View(ComputerRecord c, int outdated = 0) => new(c.Name, c.Online, c.LastSeen, c.LastScan, c.LastAttempt, c.ScanStatus, c.ScanMessage,
        ActivityOf(c.Name), c.Source, c.Added, c.Notes, c.Facts, outdated);

    /// <summary>Packages that say which program and version they install (so know which computers they'd update).</summary>
    public IReadOnlyList<VersionCheckedPackage> VersionCheckedPackages() => BuiltInCollections.VersionChecked(_packages.List());

    /// <summary>For each package, the computers with an older version of its program; most computers first.</summary>
    public IReadOnlyList<UpdateNeededView> UpdatesNeeded()
    {
        var packages = VersionCheckedPackages();
        var byPackage = new Dictionary<string, List<OutdatedComputerView>>(StringComparer.OrdinalIgnoreCase);
        var programs = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var subject in _db.Subjects())
        {
            foreach (var o in OutdatedSoftware.Find(subject.Software, packages))
            {
                if (!byPackage.TryGetValue(o.Package, out var list))
                {
                    list = [];
                    byPackage[o.Package] = list;
                    programs[o.Package] = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                }
                // Find gives one entry per package, but keep a computer once if two packages' names overlap.
                var existing = list.FindIndex(x => x.Computer.Equals(subject.Computer.Name, StringComparison.OrdinalIgnoreCase));
                if (existing < 0)
                {
                    list.Add(new OutdatedComputerView(subject.Computer.Name, o.Program, o.Installed, subject.Computer.Online));
                }
                else if (Core.Common.VersionComparer.Instance.Compare(o.Installed, list[existing].Installed) < 0)
                {
                    list[existing] = list[existing] with { Program = o.Program, Installed = o.Installed };
                }
                programs[o.Package].Add(o.Program);
            }
        }
        return [.. packages
            .Where(p => byPackage.ContainsKey(p.Package))
            .Select(p => new UpdateNeededView(p.Package, p.Version, [.. programs[p.Package]],
                [.. byPackage[p.Package].OrderBy(c => c.Computer, StringComparer.OrdinalIgnoreCase)]))
            .OrderByDescending(u => u.Computers.Count)
            .ThenBy(u => u.Package, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>After a deployment, rescans the computers it worked on, so the inventory shows what's on them now.</summary>
    public void AfterDeployment(DeploymentRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (_scanner is null)
        {
            return;
        }
        var known = _db.Computers().Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Every computer it reached: installed, skipped as already up to date, or failed part-way.
        var done = record.Results
            .Where(r => r.Status is RunStatus.Success or RunStatus.Warning or RunStatus.Skipped or RunStatus.Failed && known.Contains(r.Computer))
            .Select(r => r.Computer)
            .ToList();
        if (done.Count > 0)
        {
            Queue(done);
        }
    }

    /// <summary>Adds computers, and queues a scan of the new ones if asked.</summary>
    public AddComputersResult Add(IReadOnlyList<string> names, string source, bool scan)
    {
        var added = _db.Add(names, source, _time.GetUtcNow());
        var already = names.Select(n => n.Trim()).Where(n => n.Length > 0 && !added.Contains(n, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (added.Count > 0)
        {
            Log.Added(_log, added.Count, source);
        }
        if (scan && added.Count > 0)
        {
            Queue(added);
        }
        return new AddComputersResult(added, already);
    }

    /// <summary>Queues scans. Computers already waiting or being scanned aren't queued twice.</summary>
    public ScanQueued Queue(IEnumerable<string> names)
    {
        if (_scanner is null)
        {
            throw new InvalidOperationException("Scanning needs the runners (runners\\win-x64\\ODRunner.exe) installed next to opendeploy-server.exe.");
        }
        var known = _db.Computers().ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var unknown = new List<string>();
        var queued = 0;
        foreach (var n in names.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!known.TryGetValue(n, out var record))
            {
                unknown.Add(n);
                continue;
            }
            if (_activity.TryAdd(record.Name, Activities.Queued))
            {
                _queue.Writer.TryWrite(record.Name);
                queued++;
            }
        }
        return new ScanQueued(queued, unknown);
    }

    public int Remove(IReadOnlyList<string> names) => _db.Remove(names);

    /// <summary>Works out collections from the inventory as it is now: OpenDeploy's own, and the ones people made.</summary>
    public CollectionEvaluator Evaluator(IEnumerable<CollectionDefinition>? extra = null)
    {
        var packages = VersionCheckedPackages();
        var builtIn = BuiltInCollections.Create(packages);
        var saved = _db.Collections();
        var all = builtIn.Concat(saved);
        if (extra is not null)
        {
            var replace = extra.ToList();
            all = all.Where(c => !replace.Any(r => r.Id.Equals(c.Id, StringComparison.OrdinalIgnoreCase))).Concat(replace);
        }
        return new CollectionEvaluator(_db.Subjects(), all.ToList(), _time.GetUtcNow(), packages);
    }

    /// <summary>The computers in collections (by ID or name).</summary>
    public IReadOnlyList<string> ComputersIn(IEnumerable<string> collections)
    {
        var evaluator = Evaluator();
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in collections)
        {
            var found = evaluator.Find(c) ?? throw new KeyNotFoundException($"There's no collection called '{c}'.");
            names.UnionWith(evaluator.Members(found.Id));
        }
        return [.. names];
    }

    public WakeResult Wake(IReadOnlyList<string> names)
    {
        var known = _db.Computers().ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var sent = new List<string>();
        var none = new List<string>();
        foreach (var n in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (known.GetValueOrDefault(n)?.Facts is not { MacAddresses.Count: > 0 } facts)
            {
                none.Add(n);
                continue;
            }
            _wake.Send(facts.MacAddresses, facts.IpAddresses);
            sent.Add(known[n].Name);
        }
        return new WakeResult(sent, none);
    }

    /// <summary>Adds computers from the parts of Active Directory in the settings (and removes ones that left, if asked).</summary>
    public SyncResult SyncNow()
    {
        var settings = Settings;
        if (settings.ActiveDirectory.Count == 0)
        {
            return new SyncResult([], [], ["No part of Active Directory is chosen in the inventory settings."]);
        }
        if (_directory is null)
        {
            throw new PlatformNotSupportedException("Adding computers from Active Directory needs the server to run on Windows.");
        }
        _lastSyncTry = _time.GetUtcNow();
        var added = new List<string>();
        var removed = new List<string>();
        var problems = new List<string>();
        foreach (var source in settings.ActiveDirectory)
        {
            var label = "Active Directory: " + source.Describe();
            IReadOnlyList<string> found;
            try
            {
                found = _directory.FindComputers(new DirectoryQuery
                {
                    SearchBase = Blank(source.SearchBase),
                    Group = Blank(source.Group),
                    Filter = Blank(source.Filter),
                    IncludeDisabled = source.IncludeDisabled,
                });
            }
#pragma warning disable CA1031 // A directory problem is reported in the console, not fatal.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                problems.Add($"{source.Describe()}: {ex.Message}");
                continue;
            }
            added.AddRange(Add(found, label, scan: true).Added);
            if (source.RemoveMissing && found.Count > 0)
            {
                var keep = found.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var gone = _db.Computers().Where(c => c.Source == label && !keep.Contains(c.Name)).Select(c => c.Name).ToList();
                if (gone.Count > 0)
                {
                    _db.Remove(gone);
                    removed.AddRange(gone);
                }
            }
        }
        LastSync = _time.GetUtcNow();
        SyncProblem = problems.Count == 0 ? null : string.Join(" ", problems);
        return new SyncResult(added, removed, problems);
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var dispatcher = DispatchAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DoDueWorkAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // The loop must keep going whatever one pass ran into.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Log.Failed(_log, ex);
            }
            try
            {
                await _nudge.WaitAsync(_timings.Tick, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
        _queue.Writer.TryComplete();
        try
        {
            await dispatcher.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Checks who's online, queues scans that are due, syncs Active Directory and trims history, as each falls due.</summary>
    internal async Task DoDueWorkAsync(CancellationToken ct)
    {
        var settings = Settings;
        var now = _time.GetUtcNow();
        var cameOnline = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (settings.SyncEveryHours > 0 && settings.ActiveDirectory.Count > 0 && _directory is not null &&
            now - _lastSyncTry >= TimeSpan.FromHours(settings.SyncEveryHours))
        {
            var r = SyncNow();
            foreach (var p in r.Problems)
            {
                Log.SyncProblem(_log, p);
            }
        }

        if (settings.HeartbeatMinutes > 0 && _scanner is not null && now - _lastCheck >= TimeSpan.FromMinutes(settings.HeartbeatMinutes))
        {
            _lastCheck = now;
            var computers = _db.Computers();
            using var gate = new SemaphoreSlim(_timings.CheckParallelism);
            await Task.WhenAll(computers.Select(async c =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (_activity.ContainsKey(c.Name))
                    {
                        return; // being scanned: the scan says whether it's online
                    }
                    var online = await _scanner.IsOnlineAsync(c.Name, ct).ConfigureAwait(false);
                    _db.SetOnline(c.Name, online, _time.GetUtcNow());
                    if (online && c.Online != true)
                    {
                        lock (cameOnline)
                        {
                            cameOnline.Add(c.Name);
                        }
                    }
                }
                finally
                {
                    gate.Release();
                }
            })).ConfigureAwait(false);
            LastCheck = _time.GetUtcNow();
        }

        if (settings.ScanEveryHours > 0 && _scanner is not null)
        {
            var dueBefore = now - TimeSpan.FromHours(settings.ScanEveryHours);
            var due = _db.Computers().Where(c =>
                    (c.LastScan is null || c.LastScan < dueBefore) &&
                    (c.LastAttempt is null || now - c.LastAttempt >= _timings.RetryAfter || (settings.ScanWhenOnline && cameOnline.Contains(c.Name))) &&
                    // With checks on, don't knock on computers known to be off.
                    (settings.HeartbeatMinutes == 0 || c.Online != false))
                .Select(c => c.Name)
                .ToList();
            if (due.Count > 0)
            {
                Queue(due);
            }
        }

        if (now - _lastPrune >= TimeSpan.FromDays(1))
        {
            _lastPrune = now;
            var pruned = _db.PruneChanges(now.AddDays(-settings.KeepChangesDays));
            if (pruned > 0)
            {
                Log.Pruned(_log, pruned);
            }
        }
    }

    /// <summary>Takes computers off the queue and scans them, a few at a time.</summary>
    private async Task DispatchAsync(CancellationToken ct)
    {
        var running = new List<Task>();
        try
        {
            await foreach (var computer in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                while (Volatile.Read(ref _running) >= Settings.ThrottleLimit)
                {
                    await _slotFreed.WaitAsync(ct).ConfigureAwait(false);
                }
                Interlocked.Increment(ref _running);
                running.RemoveAll(t => t.IsCompleted);
                running.Add(Task.Run(() => ScanOneAsync(computer, ct), CancellationToken.None));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Stopping: the scans running now stop too.
        }
        // Wait for them, so none writes to the database after it's closed.
        await Task.WhenAll(running).ConfigureAwait(false);
    }

    private async Task ScanOneAsync(string computer, CancellationToken ct)
    {
        try
        {
            _activity[computer] = Activities.Scanning;
            var settings = Settings;
            var request = new ScanRequest
            {
                Scanners = [.. settings.Scanners],
                Custom = [.. settings.CustomScanners],
            };
            var outcome = await _scanner!.ScanAsync(computer, request, TimeSpan.FromMinutes(settings.ScanTimeoutMinutes), ct).ConfigureAwait(false);
            var now = _time.GetUtcNow();
            if (outcome.Report is { } report)
            {
                var changes = _db.SaveScan(computer, report, now);
                Log.Scanned(_log, computer, outcome.Status, changes.Count);
            }
            else
            {
                _db.SaveScanFailure(computer, outcome.Status, outcome.Message ?? outcome.Status, now);
                Log.ScanFailed(_log, computer, outcome.Status, outcome.Message);
            }
        }
        catch (KeyNotFoundException)
        {
            // Removed from the inventory while it was being scanned.
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // One computer's problem must not stop the others.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log.ScanCrashed(_log, ex, computer);
        }
        finally
        {
            _activity.TryRemove(computer, out _);
            Interlocked.Decrement(ref _running);
            _slotFreed.Release();
        }
    }

    /// <summary>Waits until nothing is queued or being scanned. For tests.</summary>
    public async Task WaitForScansAsync(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (!_activity.IsEmpty)
        {
            if (DateTime.UtcNow > until)
            {
                throw new TimeoutException("Scans didn't finish in time.");
            }
            await Task.Delay(20).ConfigureAwait(false);
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        _slotFreed.Dispose();
        _nudge.Dispose();
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Inventory: added {Count} computer(s) from {Source}")]
        public static partial void Added(ILogger logger, int count, string source);

        [LoggerMessage(Level = LogLevel.Information, Message = "Inventory: scanned {Computer} ({Status}), {Changes} change(s)")]
        public static partial void Scanned(ILogger logger, string computer, string status, int changes);

        [LoggerMessage(Level = LogLevel.Information, Message = "Inventory: couldn't scan {Computer} ({Status}): {Message}")]
        public static partial void ScanFailed(ILogger logger, string computer, string status, string? message);

        [LoggerMessage(Level = LogLevel.Error, Message = "Inventory: scanning {Computer} failed")]
        public static partial void ScanCrashed(ILogger logger, Exception ex, string computer);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory: Active Directory: {Problem}")]
        public static partial void SyncProblem(ILogger logger, string problem);

        [LoggerMessage(Level = LogLevel.Information, Message = "Inventory: removed {Count} change(s) older than the history setting")]
        public static partial void Pruned(ILogger logger, int count);

        [LoggerMessage(Level = LogLevel.Error, Message = "Inventory: background work failed")]
        public static partial void Failed(ILogger logger, Exception ex);
    }
}
