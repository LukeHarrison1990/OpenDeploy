using System.Runtime.InteropServices;

namespace OpenDeploy.Core.Common;

/// <summary>
/// Reads a SQLite database with the SQLite engine that comes with Windows 10 and later
/// (winsqlite3.dll), so reading PDQ Deploy's database or WinGet's index needs nothing extra
/// installed or shipped. (Elsewhere, such as in tests on Linux, the process can map
/// winsqlite3.dll to the system's own SQLite library: they share the same C interface.)
/// </summary>
public sealed partial class WinSqlite : IDisposable
{
    private const int Ok = 0;
    private const int Row = 100;
    private const int Done = 101;
    private const int OpenReadOnly = 0x1;
    private const int OpenReadWrite = 0x2;
    private const int OpenCreate = 0x4;
    private const int OpenFullMutex = 0x10000;
    private const int TypeInteger = 1;
    private const int TypeFloat = 2;
    private const int TypeNull = 5;

    private nint _db;

    /// <summary>
    /// Outside Windows (development and tests on Linux or macOS), winsqlite3.dll is the system's
    /// own SQLite library, which has the same interface.
    /// </summary>
    static WinSqlite()
    {
        if (!OperatingSystem.IsWindows())
        {
            NativeLibrary.SetDllImportResolver(typeof(WinSqlite).Assembly, (name, assembly, path) =>
                name == "winsqlite3.dll" && (NativeLibrary.TryLoad("libsqlite3.so.0", out var lib) || NativeLibrary.TryLoad("libsqlite3.dylib", out lib)) ? lib : 0);
        }
    }

    /// <param name="readOnly">
    /// Open without the right to change it. PDQ Deploy's database is opened read-write, though
    /// nothing is written, so SQLite can read the changes still in its write-ahead log.
    /// </param>
    /// <param name="create">Create the database if it doesn't exist (for OpenDeploy's own databases).</param>
    public WinSqlite(string path, bool readOnly = false, bool create = false)
    {
        var flags = (readOnly ? OpenReadOnly : OpenReadWrite) | (create && !readOnly ? OpenCreate : 0) | OpenFullMutex;
        if (Open(path, out _db, flags, 0) != Ok)
        {
            var message = Error();
            Dispose();
            throw new InvalidOperationException($"Couldn't open {Path.GetFileName(path)}: {message}");
        }
        // Wait for a moment rather than fail when another connection is writing.
        _ = BusyTimeout(_db, 10_000);
    }

    /// <summary>Every row of a table (columns by name). Empty if there's no such table.</summary>
    public List<IReadOnlyDictionary<string, object?>> Table(string table)
    {
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        if (!HasTable(table))
        {
            return rows;
        }
        Run($"SELECT * FROM \"{table.Replace("\"", "\"\"", StringComparison.Ordinal)}\"", rows);
        return rows;
    }

    private HashSet<string>? _tables;

    private HashSet<string> Tables()
    {
        if (_tables is null)
        {
            var rows = new List<IReadOnlyDictionary<string, object?>>();
            Run("SELECT name FROM sqlite_master WHERE type = 'table'", rows);
            _tables = new HashSet<string>(rows.Select(r => r["name"] as string ?? string.Empty), StringComparer.OrdinalIgnoreCase);
        }
        return _tables;
    }

    /// <summary>The rows a query returns (columns by name). Parameters are ?1, ?2, ... (or plain ?) in the SQL.</summary>
    public List<IReadOnlyDictionary<string, object?>> Query(string sql, params object?[] args)
    {
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        Run(sql, rows, args);
        return rows;
    }

    /// <summary>Runs a statement that returns no rows. Returns how many rows it changed.</summary>
    public int Execute(string sql, params object?[] args)
    {
        Run(sql, null, args);
        return Changes(_db);
    }

    /// <summary>Runs several statements (no parameters), e.g. to create tables.</summary>
    public void ExecuteScript(string sql)
    {
        ObjectDisposedException.ThrowIf(_db == 0, this);
        if (Exec(_db, sql, 0, 0, out var error) != Ok)
        {
            var message = error == 0 ? Error() : Marshal.PtrToStringUTF8(error) ?? "unknown error";
            if (error != 0)
            {
                Free(error);
            }
            throw new InvalidOperationException($"Couldn't update the database: {message}");
        }
        _tables = null;
    }

    /// <summary>The first column of the first row, or null.</summary>
    public object? Scalar(string sql, params object?[] args)
    {
        var rows = Query(sql, args);
        return rows.Count == 0 ? null : rows[0].Values.FirstOrDefault();
    }

    public long LastInsertId => LastInsertRowId(_db);

    /// <summary>Runs work in a transaction: committed if it returns, rolled back if it throws.</summary>
    public T InTransaction<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        ExecuteScript("BEGIN IMMEDIATE");
        try
        {
            var result = work();
            ExecuteScript("COMMIT");
            return result;
        }
        catch
        {
            ExecuteScript("ROLLBACK");
            throw;
        }
    }

    /// <summary>Whether the database has this table.</summary>
    public bool HasTable(string table) => Tables().Contains(table);

    private void Run(string sql, List<IReadOnlyDictionary<string, object?>>? rows, params object?[] args)
    {
        ObjectDisposedException.ThrowIf(_db == 0, this);
        if (Prepare(_db, sql, -1, out var statement, 0) != Ok)
        {
            throw new InvalidOperationException($"Couldn't read the database: {Error()}");
        }
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                var index = i + 1;
                var bound = args[i] switch
                {
                    null => BindNull(statement, index),
                    string text => BindText(statement, index, text),
                    bool b => BindInt64(statement, index, b ? 1 : 0),
                    int n => BindInt64(statement, index, n),
                    long n => BindInt64(statement, index, n),
                    double d => BindDouble(statement, index, d),
                    DateTimeOffset t => BindText(statement, index, t.ToString("o", System.Globalization.CultureInfo.InvariantCulture)),
                    _ => throw new ArgumentException($"Can't store a {args[i]!.GetType().Name} in the database."),
                };
                if (bound != Ok)
                {
                    throw new InvalidOperationException($"Couldn't use a value in the database: {Error()}");
                }
            }
            var count = ColumnCount(statement);
            var names = Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUTF8(ColumnName(statement, i)) ?? $"c{i}").ToArray();
            int result;
            while ((result = Step(statement)) == Row)
            {
                if (rows is null)
                {
                    continue;
                }
                var row = new Dictionary<string, object?>(count, StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < count; i++)
                {
                    row[names[i]] = ColumnType(statement, i) switch
                    {
                        TypeNull => null,
                        TypeInteger => ColumnInt64(statement, i),
                        TypeFloat => ColumnDouble(statement, i),
                        _ => Marshal.PtrToStringUTF8(ColumnText(statement, i)),
                    };
                }
                rows.Add(row);
            }
            if (result != Done)
            {
                throw new InvalidOperationException($"Couldn't {(rows is null ? "update" : "read")} the database: {Error()}");
            }
        }
        finally
        {
            _ = Finalize(statement);
        }
    }

    private string Error() => _db == 0 ? "unknown error" : Marshal.PtrToStringUTF8(ErrorMessage(_db)) ?? "unknown error";

    public void Dispose()
    {
        if (_db != 0)
        {
            _ = Close(_db);
            _db = 0;
        }
    }

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_open_v2", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Open(string path, out nint db, int flags, nint vfs);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_close_v2")]
    private static partial int Close(nint db);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_prepare_v2", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Prepare(nint db, string sql, int length, out nint statement, nint tail);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_step")]
    private static partial int Step(nint statement);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_finalize")]
    private static partial int Finalize(nint statement);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_column_count")]
    private static partial int ColumnCount(nint statement);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_column_name")]
    private static partial nint ColumnName(nint statement, int column);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_column_type")]
    private static partial int ColumnType(nint statement, int column);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_column_int64")]
    private static partial long ColumnInt64(nint statement, int column);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_column_double")]
    private static partial double ColumnDouble(nint statement, int column);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_column_text")]
    private static partial nint ColumnText(nint statement, int column);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_errmsg")]
    private static partial nint ErrorMessage(nint db);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_exec", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Exec(nint db, string sql, nint callback, nint state, out nint error);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_free")]
    private static partial void Free(nint memory);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_busy_timeout")]
    private static partial int BusyTimeout(nint db, int milliseconds);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_changes")]
    private static partial int Changes(nint db);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_last_insert_rowid")]
    private static partial long LastInsertRowId(nint db);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_bind_null")]
    private static partial int BindNull(nint statement, int index);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_bind_int64")]
    private static partial int BindInt64(nint statement, int index, long value);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_bind_double")]
    private static partial int BindDouble(nint statement, int index, double value);

    // SQLITE_TRANSIENT (-1): SQLite copies the text, so the marshalled buffer can be freed straight away.
    private static int BindText(nint statement, int index, string value) => BindTextRaw(statement, index, value, -1, -1);

    [LibraryImport("winsqlite3.dll", EntryPoint = "sqlite3_bind_text", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int BindTextRaw(nint statement, int index, string value, int length, nint destructor);
}
