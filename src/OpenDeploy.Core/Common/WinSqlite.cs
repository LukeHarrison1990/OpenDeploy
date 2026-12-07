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
    private const int TypeInteger = 1;
    private const int TypeFloat = 2;
    private const int TypeNull = 5;

    private nint _db;

    /// <param name="readOnly">
    /// Open without the right to change it. PDQ Deploy's database is opened read-write, though
    /// nothing is written, so SQLite can read the changes still in its write-ahead log.
    /// </param>
    public WinSqlite(string path, bool readOnly = false)
    {
        if (Open(path, out _db, readOnly ? OpenReadOnly : OpenReadWrite, 0) != Ok)
        {
            var message = Error();
            Dispose();
            throw new InvalidOperationException($"Couldn't open {Path.GetFileName(path)}: {message}");
        }
    }

    /// <summary>Every row of a table (columns by name). Empty if there's no such table.</summary>
    public List<IReadOnlyDictionary<string, object?>> Table(string table)
    {
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        if (!HasTable(table))
        {
            return rows;
        }
        Query($"SELECT * FROM \"{table.Replace("\"", "\"\"", StringComparison.Ordinal)}\"", rows);
        return rows;
    }

    private HashSet<string>? _tables;

    private HashSet<string> Tables()
    {
        if (_tables is null)
        {
            var rows = new List<IReadOnlyDictionary<string, object?>>();
            Query("SELECT name FROM sqlite_master WHERE type = 'table'", rows);
            _tables = new HashSet<string>(rows.Select(r => r["name"] as string ?? string.Empty), StringComparer.OrdinalIgnoreCase);
        }
        return _tables;
    }

    /// <summary>The rows a query returns (columns by name).</summary>
    public List<IReadOnlyDictionary<string, object?>> Query(string sql)
    {
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        Query(sql, rows);
        return rows;
    }

    /// <summary>Whether the database has this table.</summary>
    public bool HasTable(string table) => Tables().Contains(table);

    private void Query(string sql, List<IReadOnlyDictionary<string, object?>> rows)
    {
        if (Prepare(_db, sql, -1, out var statement, 0) != Ok)
        {
            throw new InvalidOperationException($"Couldn't read the database: {Error()}");
        }
        try
        {
            var count = ColumnCount(statement);
            var names = Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUTF8(ColumnName(statement, i)) ?? $"c{i}").ToArray();
            int result;
            while ((result = Step(statement)) == Row)
            {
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
                throw new InvalidOperationException($"Couldn't read the database: {Error()}");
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
}
