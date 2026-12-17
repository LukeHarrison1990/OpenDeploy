using System.Globalization;
using System.Text.Json;
using OpenDeploy.Core.Common;
using OpenDeploy.Protocol;

namespace OpenDeploy.Core.Inventory;

/// <summary>How the last scan of a computer went.</summary>
public static class ScanStatuses
{
    public const string Success = "Success";

    /// <summary>Scanned, but some parts failed (see the scan's errors).</summary>
    public const string Partial = "Partial";

    public const string Failed = "Failed";
    public const string Offline = "Offline";
}

/// <summary>A computer in the inventory, without its full scan.</summary>
public sealed class ComputerRecord
{
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset Added { get; set; }

    /// <summary>How it was added: Manual, Active Directory, File, ...</summary>
    public string? Source { get; set; }

    /// <summary>Whether it answered the last check, or null before the first.</summary>
    public bool? Online { get; set; }

    public DateTimeOffset? LastSeen { get; set; }
    public DateTimeOffset? LastChecked { get; set; }

    /// <summary>The last scan that worked (fully or partly).</summary>
    public DateTimeOffset? LastScan { get; set; }

    /// <summary>The last time a scan was tried, whatever happened.</summary>
    public DateTimeOffset? LastAttempt { get; set; }

    public string? ScanStatus { get; set; }
    public string? ScanMessage { get; set; }
    public string? Notes { get; set; }
    public ComputerFacts? Facts { get; set; }
}

/// <summary>A change to a computer, when it was seen.</summary>
public sealed record StoredChange(long Id, string Computer, DateTimeOffset Time, string Kind, string Item, string? Detail);

/// <summary>A program across the inventory: how many computers have it, in how many versions.</summary>
public sealed record SoftwareSummary(string Name, string? Publisher, int Computers, IReadOnlyList<string> Versions);

/// <summary>One computer with a program.</summary>
public sealed record SoftwareInstall(string Computer, string Name, string? Version, string? User);

/// <summary>
/// The inventory: every computer, its latest scan, what changed over time, collections and
/// settings, in one SQLite database (Inventory.db in the data folder). It uses the SQLite
/// that comes with Windows, like the rest of OpenDeploy, so nothing extra is installed.
/// Safe to use from several threads.
/// </summary>
public sealed class InventoryDatabase : IDisposable
{
    private const int SchemaVersion = 1;
    public const string FileName = "Inventory.db";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly WinSqlite _db;
    private readonly Lock _lock = new();

    public InventoryDatabase(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        FilePath = path;
        _db = new WinSqlite(path, create: true);
        try
        {
            Migrate();
        }
        catch
        {
            _db.Dispose();
            throw;
        }
    }

    public string FilePath { get; }

    public static InventoryDatabase Open(OpenDeployPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new InventoryDatabase(System.IO.Path.Combine(paths.Root, FileName));
    }

    private void Migrate()
    {
        _db.ExecuteScript("PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA foreign_keys = ON;");
        var version = Convert.ToInt32(_db.Scalar("PRAGMA user_version") ?? 0L, CultureInfo.InvariantCulture);
        if (version >= SchemaVersion)
        {
            return;
        }
        _db.ExecuteScript("""
            CREATE TABLE IF NOT EXISTS computers (
                name TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
                added TEXT NOT NULL,
                source TEXT,
                online INTEGER,
                last_seen TEXT,
                last_checked TEXT,
                last_scan TEXT,
                last_attempt TEXT,
                scan_status TEXT,
                scan_message TEXT,
                notes TEXT,
                facts TEXT,
                report TEXT
            );
            CREATE TABLE IF NOT EXISTS software (
                computer TEXT NOT NULL COLLATE NOCASE REFERENCES computers(name) ON DELETE CASCADE,
                name TEXT NOT NULL COLLATE NOCASE,
                version TEXT,
                publisher TEXT,
                user TEXT
            );
            CREATE INDEX IF NOT EXISTS software_computer ON software(computer);
            CREATE INDEX IF NOT EXISTS software_name ON software(name);
            CREATE TABLE IF NOT EXISTS hotfixes (
                computer TEXT NOT NULL COLLATE NOCASE REFERENCES computers(name) ON DELETE CASCADE,
                id TEXT NOT NULL COLLATE NOCASE
            );
            CREATE INDEX IF NOT EXISTS hotfixes_computer ON hotfixes(computer);
            CREATE TABLE IF NOT EXISTS changes (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                computer TEXT NOT NULL COLLATE NOCASE,
                time TEXT NOT NULL,
                kind TEXT NOT NULL,
                item TEXT NOT NULL,
                detail TEXT
            );
            CREATE INDEX IF NOT EXISTS changes_computer ON changes(computer, time);
            CREATE INDEX IF NOT EXISTS changes_time ON changes(time);
            CREATE TABLE IF NOT EXISTS collections (
                id TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
                definition TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS settings (
                key TEXT NOT NULL PRIMARY KEY,
                value TEXT
            );
            PRAGMA user_version = 1;
            """);
    }

    // ---- Computers ----

    public IReadOnlyList<ComputerRecord> Computers()
    {
        lock (_lock)
        {
            return [.. _db.Query("SELECT name, added, source, online, last_seen, last_checked, last_scan, last_attempt, scan_status, scan_message, notes, facts FROM computers ORDER BY name")
                .Select(Record)];
        }
    }

    public ComputerRecord? Computer(string name)
    {
        lock (_lock)
        {
            return _db.Query("SELECT name, added, source, online, last_seen, last_checked, last_scan, last_attempt, scan_status, scan_message, notes, facts FROM computers WHERE name = ?", name)
                .Select(Record).FirstOrDefault();
        }
    }

    /// <summary>The latest full scan of a computer, or null if it has never been scanned.</summary>
    public InventoryReport? Report(string name)
    {
        lock (_lock)
        {
            return _db.Scalar("SELECT report FROM computers WHERE name = ?", name) is string json ? InventoryJson.ReadReport(json) : null;
        }
    }

    /// <summary>Adds computers that aren't in the inventory yet. Returns the ones added.</summary>
    public IReadOnlyList<string> Add(IEnumerable<string> names, string source, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(names);
        var clean = names.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var n in clean)
        {
            if (n.IndexOfAny(['\\', '/', ' ', '"', '*', '?', ':', '|', '<', '>']) >= 0 && !System.Net.IPAddress.TryParse(n, out _))
            {
                throw new ArgumentException($"'{n}' isn't a computer name.");
            }
        }
        lock (_lock)
        {
            return _db.InTransaction(() =>
            {
                var added = new List<string>();
                foreach (var n in clean)
                {
                    if (_db.Execute("INSERT OR IGNORE INTO computers (name, added, source) VALUES (?, ?, ?)", n, Stamp(now), source) > 0)
                    {
                        _db.Execute("INSERT INTO changes (computer, time, kind, item, detail) VALUES (?, ?, ?, ?, ?)",
                            n, Stamp(now), ChangeKinds.Added, "Added to the inventory", source);
                        added.Add(n);
                    }
                }
                return added;
            });
        }
    }

    /// <summary>Removes computers and everything known about them (their changes are kept for the record).</summary>
    public int Remove(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var list = names.ToList();
        lock (_lock)
        {
            return _db.InTransaction(() => list.Sum(n => _db.Execute("DELETE FROM computers WHERE name = ?", n)));
        }
    }

    public void SetNotes(string name, string? notes)
    {
        lock (_lock)
        {
            if (_db.Execute("UPDATE computers SET notes = ? WHERE name = ?", string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(), name) == 0)
            {
                throw new KeyNotFoundException($"{name} isn't in the inventory.");
            }
        }
    }

    /// <summary>Records whether a computer answered a check.</summary>
    public void SetOnline(string name, bool online, DateTimeOffset now)
    {
        lock (_lock)
        {
            _db.Execute(online
                    ? "UPDATE computers SET online = 1, last_checked = ?1, last_seen = ?1 WHERE name = ?2"
                    : "UPDATE computers SET online = 0, last_checked = ?1 WHERE name = ?2",
                Stamp(now), name);
        }
    }

    /// <summary>Saves a scan: the report, its facts and programs, and what changed since the last one.</summary>
    public IReadOnlyList<InventoryChange> SaveScan(string name, InventoryReport report, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(report);
        lock (_lock)
        {
            return _db.InTransaction(() =>
            {
                var before = _db.Scalar("SELECT report FROM computers WHERE name = ?", name) is string old ? InventoryJson.ReadReport(old) : null;
                if (_db.Scalar("SELECT 1 FROM computers WHERE name = ?", name) is null)
                {
                    throw new KeyNotFoundException($"{name} isn't in the inventory.");
                }
                // A scanner that failed keeps what the last scan found, rather than wiping it.
                var merged = Merge(before, report);
                var changes = ChangeDetector.Compare(before, merged);
                var facts = ComputerFacts.From(merged);
                var status = report.Errors.Count == 0 ? ScanStatuses.Success : ScanStatuses.Partial;
                _db.Execute("""
                    UPDATE computers SET online = 1, last_seen = ?1, last_checked = ?1, last_scan = ?1, last_attempt = ?1,
                        scan_status = ?2, scan_message = ?3, facts = ?4, report = ?5 WHERE name = ?6
                    """,
                    Stamp(now), status, report.Errors.Count == 0 ? null : string.Join("\n", report.Errors),
                    JsonSerializer.Serialize(facts, Json), InventoryJson.Serialize(merged), name);

                _db.Execute("DELETE FROM software WHERE computer = ?", name);
                foreach (var s in merged.Software)
                {
                    _db.Execute("INSERT INTO software (computer, name, version, publisher, user) VALUES (?, ?, ?, ?, ?)", name, s.Name, s.Version, s.Publisher, s.User);
                }
                _db.Execute("DELETE FROM hotfixes WHERE computer = ?", name);
                foreach (var h in merged.Hotfixes)
                {
                    _db.Execute("INSERT INTO hotfixes (computer, id) VALUES (?, ?)", name, h.Id);
                }
                foreach (var c in changes)
                {
                    _db.Execute("INSERT INTO changes (computer, time, kind, item, detail) VALUES (?, ?, ?, ?, ?)", name, Stamp(now), c.Kind, c.Item, c.Detail);
                }
                return changes;
            });
        }
    }

    /// <summary>Keeps the parts of the last scan that this one couldn't read.</summary>
    internal static InventoryReport Merge(InventoryReport? before, InventoryReport after)
    {
        if (before is null || after.Errors.Count == 0)
        {
            return after;
        }
        bool Failed(string scanner) => after.Errors.Any(e => e.StartsWith(scanner + ":", StringComparison.OrdinalIgnoreCase));
        var wmi = after.Errors.Any(e => e.StartsWith("Windows Management", StringComparison.OrdinalIgnoreCase));
        if (Failed(Scanners.Software))
        {
            after.Software = before.Software;
        }
        if (Failed(Scanners.Updates) || wmi)
        {
            after.Hotfixes = before.Hotfixes;
        }
        if (Failed(Scanners.Services) || wmi)
        {
            after.Services = before.Services;
        }
        if (Failed(Scanners.Users) || wmi)
        {
            after.LocalAdministrators = before.LocalAdministrators;
        }
        if (Failed(Scanners.Printers) || wmi)
        {
            after.Printers = before.Printers;
            after.Shares = before.Shares;
        }
        if (Failed(Scanners.Disks))
        {
            after.Disks = before.Disks;
        }
        if (Failed(Scanners.Network))
        {
            after.Network = before.Network;
        }
        if (Failed(Scanners.System) || wmi)
        {
            // The registry part may have worked: fill in what WMI would have given.
            var s = after.System;
            var b = before.System;
            s.SerialNumber ??= b.SerialNumber;
            s.Chassis ??= b.Chassis;
            s.Cores ??= b.Cores;
            s.MemoryBytes ??= b.MemoryBytes;
            s.Domain ??= b.Domain;
            s.PartOfDomain ??= b.PartOfDomain;
            s.LastBoot ??= b.LastBoot;
            s.Manufacturer ??= b.Manufacturer;
            s.Model ??= b.Model;
        }
        if (Failed(Scanners.Security) || wmi)
        {
            var s = after.Security;
            var b = before.Security;
            s.TpmPresent ??= b.TpmPresent;
            s.TpmVersion ??= b.TpmVersion;
            s.AntivirusName ??= b.AntivirusName;
            s.AntivirusEnabled ??= b.AntivirusEnabled;
            s.RealTimeProtection ??= b.RealTimeProtection;
            s.AntivirusSignatures ??= b.AntivirusSignatures;
            s.AntivirusUpdated ??= b.AntivirusUpdated;
            s.FirewallOn ??= b.FirewallOn;
            s.SecureBoot ??= b.SecureBoot;
        }
        return after;
    }

    /// <summary>Records a scan that didn't work. The last good scan is kept.</summary>
    public void SaveScanFailure(string name, string status, string message, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (status == ScanStatuses.Offline)
            {
                _db.Execute("UPDATE computers SET online = 0, last_checked = ?1, last_attempt = ?1, scan_status = ?2, scan_message = ?3 WHERE name = ?4",
                    Stamp(now), status, message, name);
            }
            else
            {
                _db.Execute("UPDATE computers SET online = 1, last_seen = ?1, last_checked = ?1, last_attempt = ?1, scan_status = ?2, scan_message = ?3 WHERE name = ?4",
                    Stamp(now), status, message, name);
            }
        }
    }

    // ---- What rules and searches need ----

    /// <summary>Every computer with its programs and updates, for working out collections.</summary>
    public IReadOnlyList<RuleSubject> Subjects()
    {
        lock (_lock)
        {
            var software = new Dictionary<string, List<InstalledProgram>>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in _db.Query("SELECT computer, name, version, publisher, user FROM software"))
            {
                var computer = (string)row["computer"]!;
                if (!software.TryGetValue(computer, out var list))
                {
                    list = [];
                    software[computer] = list;
                }
                list.Add(new InstalledProgram((string)row["name"]!, row["version"] as string, row["publisher"] as string, row["user"] as string));
            }
            var hotfixes = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in _db.Query("SELECT computer, id FROM hotfixes"))
            {
                var computer = (string)row["computer"]!;
                if (!hotfixes.TryGetValue(computer, out var set))
                {
                    set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    hotfixes[computer] = set;
                }
                set.Add((string)row["id"]!);
            }
            return [.. _db.Query("SELECT name, added, source, online, last_seen, last_checked, last_scan, last_attempt, scan_status, scan_message, notes, facts FROM computers ORDER BY name")
                .Select(Record)
                .Select(c => new RuleSubject
                {
                    Computer = c,
                    Software = software.GetValueOrDefault(c.Name) ?? [],
                    Hotfixes = hotfixes.GetValueOrDefault(c.Name) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                })];
        }
    }

    /// <summary>Programs across the inventory, most widespread first. Text narrows it by name or publisher.</summary>
    public IReadOnlyList<SoftwareSummary> Software(string? text, int max = 2000)
    {
        lock (_lock)
        {
            var like = "%" + (text ?? string.Empty).Trim().Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            var rows = _db.Query("""
                SELECT name, MAX(publisher) AS publisher, COUNT(DISTINCT computer) AS computers, GROUP_CONCAT(DISTINCT IFNULL(version, '')) AS versions
                FROM software
                WHERE name LIKE ?1 ESCAPE '\' OR publisher LIKE ?1 ESCAPE '\'
                GROUP BY name COLLATE NOCASE
                ORDER BY computers DESC, name
                LIMIT ?2
                """, like, (long)max);
            return [.. rows.Select(r => new SoftwareSummary(
                (string)r["name"]!,
                r["publisher"] as string,
                Convert.ToInt32(r["computers"], CultureInfo.InvariantCulture),
                [.. ((r["versions"] as string) ?? string.Empty).Split(',').Where(v => v.Length > 0).OrderByDescending(v => v, VersionComparer.Instance)]))];
        }
    }

    /// <summary>The computers with a program (by exact name), optionally one version of it.</summary>
    public IReadOnlyList<SoftwareInstall> Installs(string name, string? version)
    {
        lock (_lock)
        {
            var rows = version is null
                ? _db.Query("SELECT computer, name, version, user FROM software WHERE name = ? ORDER BY computer", name)
                : _db.Query("SELECT computer, name, version, user FROM software WHERE name = ? AND IFNULL(version, '') = ? ORDER BY computer", name, version);
            return [.. rows.Select(r => new SoftwareInstall((string)r["computer"]!, (string)r["name"]!, r["version"] as string, r["user"] as string))];
        }
    }

    // ---- Changes ----

    /// <summary>Changes, newest first: for one computer or all, since a time.</summary>
    public IReadOnlyList<StoredChange> Changes(string? computer, DateTimeOffset? since, int max = 500)
    {
        lock (_lock)
        {
            var rows = _db.Query("""
                SELECT id, computer, time, kind, item, detail FROM changes
                WHERE (?1 IS NULL OR computer = ?1) AND (?2 IS NULL OR time >= ?2)
                ORDER BY time DESC, id DESC LIMIT ?3
                """, computer, since is { } s ? Stamp(s) : null, (long)max);
            return [.. rows.Select(r => new StoredChange(
                (long)r["id"]!, (string)r["computer"]!, Time((string)r["time"]!), (string)r["kind"]!, (string)r["item"]!, r["detail"] as string))];
        }
    }

    /// <summary>Deletes changes older than a time. Returns how many.</summary>
    public int PruneChanges(DateTimeOffset before)
    {
        lock (_lock)
        {
            return _db.Execute("DELETE FROM changes WHERE time < ?", Stamp(before));
        }
    }

    // ---- Collections and settings ----

    public IReadOnlyList<CollectionDefinition> Collections()
    {
        lock (_lock)
        {
            return [.. _db.Query("SELECT definition FROM collections")
                .Select(r => JsonSerializer.Deserialize<CollectionDefinition>((string)r["definition"]!, Json)!)
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)];
        }
    }

    public void SaveCollection(CollectionDefinition collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        lock (_lock)
        {
            _db.Execute("INSERT INTO collections (id, definition) VALUES (?1, ?2) ON CONFLICT(id) DO UPDATE SET definition = ?2",
                collection.Id, JsonSerializer.Serialize(collection, Json));
        }
    }

    /// <summary>Deletes a collection; collections in it (if it's a folder) move up to its parent.</summary>
    public bool DeleteCollection(string id)
    {
        lock (_lock)
        {
            return _db.InTransaction(() =>
            {
                var definition = _db.Scalar("SELECT definition FROM collections WHERE id = ?", id) as string;
                if (definition is null)
                {
                    return false;
                }
                var parent = JsonSerializer.Deserialize<CollectionDefinition>(definition, Json)!.Parent;
                foreach (var row in _db.Query("SELECT definition FROM collections"))
                {
                    var c = JsonSerializer.Deserialize<CollectionDefinition>((string)row["definition"]!, Json)!;
                    if (string.Equals(c.Parent, id, StringComparison.OrdinalIgnoreCase))
                    {
                        c.Parent = parent;
                        _db.Execute("UPDATE collections SET definition = ? WHERE id = ?", JsonSerializer.Serialize(c, Json), c.Id);
                    }
                }
                _db.Execute("DELETE FROM collections WHERE id = ?", id);
                return true;
            });
        }
    }

    public T? GetSetting<T>(string key) where T : class
    {
        lock (_lock)
        {
            return _db.Scalar("SELECT value FROM settings WHERE key = ?", key) is string json ? JsonSerializer.Deserialize<T>(json, Json) : null;
        }
    }

    public void SetSetting<T>(string key, T value)
    {
        lock (_lock)
        {
            _db.Execute("INSERT INTO settings (key, value) VALUES (?1, ?2) ON CONFLICT(key) DO UPDATE SET value = ?2", key, JsonSerializer.Serialize(value, Json));
        }
    }

    public void Dispose() => _db.Dispose();

    private static ComputerRecord Record(IReadOnlyDictionary<string, object?> r) => new()
    {
        Name = (string)r["name"]!,
        Added = Time((string)r["added"]!),
        Source = r["source"] as string,
        Online = r["online"] is long o ? o != 0 : null,
        LastSeen = r["last_seen"] is string a ? Time(a) : null,
        LastChecked = r["last_checked"] is string b ? Time(b) : null,
        LastScan = r["last_scan"] is string c ? Time(c) : null,
        LastAttempt = r["last_attempt"] is string d ? Time(d) : null,
        ScanStatus = r["scan_status"] as string,
        ScanMessage = r["scan_message"] as string,
        Notes = r["notes"] as string,
        Facts = r["facts"] is string f ? JsonSerializer.Deserialize<ComputerFacts>(f, Json) : null,
    };

    /// <summary>Times are stored as UTC ISO 8601 text, which sorts and compares as text.</summary>
    private static string Stamp(DateTimeOffset t) => t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static DateTimeOffset Time(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
}
