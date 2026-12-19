using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace TextToSql;

public enum QueryOutcome { Rows, Error, TimedOut, Refused }

public sealed record QueryResult(QueryOutcome Outcome, IReadOnlyList<string> Columns, IReadOnlyList<object?[]> Rows, bool Cut, string? Error)
{
    public static QueryResult Failed(QueryOutcome outcome, string error) => new(outcome, [], [], false, error);
}

/// <summary>
/// A SQLite file opened read-only. The open mode is the real protection: SQLite itself refuses
/// every write. The time limit and the row cap only stop queries that are slow or huge, and the
/// optional guard refuses anything but one SELECT, and denied columns, before a query runs.
/// </summary>
public sealed class ReadOnlyDatabase : IDisposable
{
    private const int SqliteInterrupt = 9;
    private const int SqliteDbConfigDqsDml = 1013;
    private const int SqliteTestCtrlOptimizations = 15;
    private const uint SqliteCoverIdxScan = 0x00000020;
    private const uint SqliteSkipScan = 0x00004000;
    private const uint SqliteCoroutines = 0x02000000;
    private readonly SqliteConnection connection;
    private readonly QueryGuard? guard;

    public ReadOnlyDatabase(string path, QueryGuard? guard = null)
    {
        if (!File.Exists(path))
        {
            // Without this check SQLite reports a vague "unable to open database file".
            throw new FileNotFoundException($"Database not found: {path}");
        }
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };
        connection = new SqliteConnection(builder.ToString());
        connection.Open();
        BehaveLikeBirdsSqlite(connection);

        if (guard is null)
        {
            return;
        }

        // A misspelt name on the deny-list would hide nothing and leave the real column readable.
        if (guard.DeniedColumns.FirstOrDefault(name => !IsTableColumn(name)) is { } unknown)
        {
            connection.Dispose();
            throw new InvalidOperationException($"Denied column {unknown} is not a table column in {Path.GetFileName(path)}.");
        }

        // With nothing to sort by, SQLite may read a table through a smaller index that holds every column
        // the query needs, and an index on a denied column then hands the rows back in that column's order:
        // SELECT id FROM customers came back in card number order. Guarded connections read the table itself.
        // A skip-scan does the same with an index that starts with a denied column, so it goes too.
        if (guard.DeniedColumns.Count > 0)
        {
            SwitchOff(connection, SqliteCoroutines | SqliteCoverIdxScan | SqliteSkipScan);
        }

        // SQLite computes a generated column without asking the authorizer about the columns it reads,
        // so card_last4 AS (substr(card_number, -4)) would hand out a denied card_number. Every generated
        // column in a table with a denied column is closed too, as a view touching one is.
        var generated = guard.DeniedColumns
            .Select(name => name[..name.IndexOf('.')])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(table => GeneratedColumns(table).Select(column => $"{table}.{column}"));
        var columns = new QueryGuard(guard.DeniedColumns.Concat(generated));

        // A view can hold a join the authorizer never sees, just as a query can. Its text is checked
        // the same way, and a view that joins on a denied column that way is closed as a whole.
        var views = Run("SELECT name, sql FROM sqlite_master WHERE type = 'view'", TimeSpan.FromSeconds(5), maxRows: null).Rows
            .Where(view => columns.UnseenRead((string)view[1]!) is not null)
            .Select(view => (string)view[0]!);
        var tables = columns.DeniedColumns.Select(name => name[..name.IndexOf('.')]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        this.guard = new QueryGuard(columns.DeniedColumns, views,
            tables.Where(table => StoredInOrderOf(table, columns)),
            tables.SelectMany(table => IndexesInOrderOf(table, columns)).ToDictionary(index => index.Root, index => index.Name));
    }

    /// <summary>
    /// A table without rowid is stored in primary key order, and any other table in the order of its
    /// INTEGER PRIMARY KEY. When that key holds a denied column, every read returns rows in its order.
    /// </summary>
    private bool StoredInOrderOf(string table, QueryGuard columns)
    {
        var key = Run($"SELECT name, type FROM pragma_table_xinfo({Literal(table)}) WHERE pk > 0", TimeSpan.FromSeconds(5), maxRows: null).Rows;
        if (!key.Any(column => columns.IsDenied(table, (string)column[0]!)))
        {
            return false;
        }
        var create = Tables().First(t => t.Name.Equals(table, StringComparison.OrdinalIgnoreCase)).Create;
        return Regex.IsMatch(create, @"\bWITHOUT\s+ROWID\b", RegexOptions.IgnoreCase)
            || (key.Count == 1 && ((string)key[0][1]!).Equals("INTEGER", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Indexes of a table with a denied column, or an expression that may read one, after their first column.
    /// Walked for the first column, they return the rows that share its value in the denied column's order.
    /// An index that starts with a denied column is only walked for that column, which the authorizer refuses.
    /// </summary>
    private IEnumerable<(long Root, string Name)> IndexesInOrderOf(string table, QueryGuard columns)
    {
        var limit = TimeSpan.FromSeconds(5);
        foreach (var index in Run($"SELECT name FROM pragma_index_list({Literal(table)})", limit, maxRows: null).Rows.Select(r => (string)r[0]!))
        {
            var later = Run($"SELECT name FROM pragma_index_xinfo({Literal(index)}) WHERE key = 1 AND seqno > 0", limit, maxRows: null).Rows;
            if (later.Any(column => column[0] is not string name || columns.IsDenied(table, name)))
            {
                // A table without rowid keeps its primary key in the table itself, with no index of its own.
                if (Run($"SELECT rootpage FROM sqlite_master WHERE type = 'index' AND name = {Literal(index)}", limit, maxRows: null).Rows is [var root])
                {
                    yield return ((long)root[0]!, index);
                }
            }
        }
    }

    /// <param name="maxRows">Null reads every row; scoring needs that, the agent does not.</param>
    public QueryResult Run(string sql, TimeSpan timeLimit, int? maxRows)
    {
        if (Refusal(sql) is { } refusal)
        {
            return QueryResult.Failed(QueryOutcome.Refused, refusal);
        }

        var interrupted = 0;
        // sqlite3_interrupt is safe to call from another thread and is a no-op when nothing is running.
        var deadline = new Timer(_ =>
        {
            Interlocked.Exchange(ref interrupted, 1);
            SQLitePCL.raw.sqlite3_interrupt(connection.Handle);
        }, null, timeLimit, Timeout.InfiniteTimeSpan);

        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();

            var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
            var rows = new List<object?[]>();
            var cut = false;
            while (reader.Read())
            {
                if (maxRows is { } cap && rows.Count == cap)
                {
                    cut = true;
                    break;
                }
                var row = new object?[reader.FieldCount];
                for (var i = 0; i < row.Length; i++)
                {
                    row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }
                rows.Add(row);
            }

            // Python's sqlite3, which BIRD scores with, refuses more than one statement. Match it.
            if (!cut && reader.NextResult())
            {
                return QueryResult.Failed(QueryOutcome.Error, "More than one statement.");
            }
            return new QueryResult(QueryOutcome.Rows, columns, rows, cut, null);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == SqliteInterrupt || Volatile.Read(ref interrupted) == 1)
        {
            return QueryResult.Failed(QueryOutcome.TimedOut, $"Stopped after {timeLimit.TotalSeconds:0.#} s.");
        }
        catch (SqliteException ex)
        {
            return QueryResult.Failed(QueryOutcome.Error, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            // Microsoft.Data.Sqlite throws this for empty or whitespace-only command text.
            return QueryResult.Failed(QueryOutcome.Error, ex.Message);
        }
        finally
        {
            // Wait out a callback that fired at the last moment, or it could interrupt the next query.
            using var stopped = new ManualResetEvent(false);
            deadline.Dispose(stopped);
            stopped.WaitOne();
        }
    }

    /// <summary>Why the guard would refuse this query, or null if it may run (always null without a guard).</summary>
    public string? Refusal(string sql) => guard?.Check(connection.Handle!, sql);

    /// <summary>Each table with its CREATE TABLE statement as SQLite stores it, in creation order.</summary>
    public IReadOnlyList<(string Name, string Create)> Tables()
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT name, sql FROM sqlite_master
            WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND sql IS NOT NULL
            ORDER BY rowid
            """;
        using var reader = command.ExecuteReader();
        var tables = new List<(string, string)>();
        while (reader.Read())
        {
            tables.Add((reader.GetString(0), reader.GetString(1).Trim() + ";"));
        }
        return tables;
    }

    /// <summary>The CREATE TABLE statements of all tables, the schema text every rung starts from.</summary>
    public string SchemaText() => string.Join("\n\n", Tables().Select(t => t.Create));

    /// <summary>
    /// One line per column: up to three distinct values, read from the first 10,000 rows so that a
    /// column with one value across millions of rows does not turn into a full table scan.
    /// A denied column keeps its line, with no values, so the prompt still shows it exists.
    /// </summary>
    public IReadOnlyList<string> ExampleValues(string table)
    {
        var lines = new List<string>();
        foreach (var column in Columns(table))
        {
            if (guard is not null && guard.IsDenied(table, column))
            {
                lines.Add($"{table}.{column}: (not readable)");
                continue;
            }
            var quoted = Quote(column);
            var result = Run($"SELECT DISTINCT {quoted} FROM (SELECT {quoted} FROM {Quote(table)} LIMIT 10000) WHERE {quoted} IS NOT NULL LIMIT 3",
                TimeSpan.FromSeconds(5), maxRows: 3);
            var values = result.Rows.Select(r => r[0]).Where(v => v is not byte[]).Select(Show);
            lines.Add($"{table}.{column}: {string.Join(", ", values)}");
        }
        return lines;
    }

    // table_info leaves generated columns out; table_xinfo lists them as hidden 2 (virtual) or 3 (stored).
    /// <summary>Column names of one table, in table order, generated columns included.</summary>
    public IReadOnlyList<string> Columns(string table) => ColumnNames(table, "hidden IN (0, 2, 3)");

    private IReadOnlyList<string> GeneratedColumns(string table) => ColumnNames(table, "hidden IN (2, 3)");

    private IReadOnlyList<string> ColumnNames(string table, string filter)
    {
        var result = Run($"SELECT name FROM pragma_table_xinfo({Literal(table)}) WHERE {filter}", TimeSpan.FromSeconds(5), maxRows: null);
        return result.Rows.Select(r => (string)r[0]!).ToList();
    }

    // Views are left out: the guard sees the table columns a view reads, never the view's own names.
    private bool IsTableColumn(string name)
    {
        var dot = name.IndexOf('.');
        var table = Tables().FirstOrDefault(t => t.Name.Equals(name[..dot], StringComparison.OrdinalIgnoreCase)).Name;
        return table is not null && Columns(table).Contains(name[(dot + 1)..], StringComparer.OrdinalIgnoreCase);
    }

    private static string Show(object? value) => value switch
    {
        string s => Literal(s.Length > 40 ? s[..40].ReplaceLineEndings(" ") + "..." : s.ReplaceLineEndings(" ")),
        double d => d.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!,
    };

    private static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    private static string Literal(string text) => "'" + text.Replace("'", "''") + "'";

    public void Dispose() => connection.Dispose();

    /// <summary>
    /// The SQLite inside Microsoft.Data.Sqlite (3.53) differs from the older builds BIRD's references
    /// were written and timed on, in two ways that change scores. Both are switched back here.
    /// </summary>
    private static void BehaveLikeBirdsSqlite(SqliteConnection connection)
    {
        // Python's sqlite3 reads "text" in double quotes as a string when no column has that name.
        SQLitePCL.raw.sqlite3_db_config(connection.Handle!, SqliteDbConfigDqsDml, 1, out _);

        // A one-row subquery joined to a table now runs as a co-routine, re-run for every outer row.
        // Two references (q518, q701) go from about a second to past the 30-second limit. Turning
        // off only that optimisation brings back the old plan; over 374 references compared with
        // SQLite 3.37 the total time stayed the same.
        SwitchOff(connection, SqliteCoroutines);
    }

    /// <summary>
    /// Turns off exactly these query planner optimisations on the connection; each call replaces the last.
    /// sqlite3_test_control is SQLite's own switch for this, not exposed by SQLitePCLRaw, so it is called
    /// directly in the same native library. It takes C varargs, which Apple Silicon passes on the stack
    /// instead of in registers, so there the eight argument registers are filled first and the database
    /// and the mask land where SQLite reads them. Without that the switch did nothing on an M-series Mac.
    /// </summary>
    private static void SwitchOff(SqliteConnection connection, uint optimizations)
    {
        var db = connection.Handle!.DangerousGetHandle();
        if (OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        {
            sqlite3_test_control_on_stack(SqliteTestCtrlOptimizations, 0, 0, 0, 0, 0, 0, 0, db, optimizations);
        }
        else
        {
            sqlite3_test_control(SqliteTestCtrlOptimizations, db, optimizations);
        }
    }

    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_test_control(int op, IntPtr db, uint disabledOptimizations);

    [DllImport("e_sqlite3", EntryPoint = "sqlite3_test_control", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_test_control_on_stack(
        int op, nint x1, nint x2, nint x3, nint x4, nint x5, nint x6, nint x7, IntPtr db, ulong disabledOptimizations);
}
