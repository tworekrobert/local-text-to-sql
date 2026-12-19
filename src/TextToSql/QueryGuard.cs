using System.Text.RegularExpressions;
using SQLitePCL;

namespace TextToSql;

/// <summary>
/// Checks a query before it runs, for the places where a person or another agent asks the questions
/// (ask, the MCP server). The benchmark never uses it: BIRD has no columns to hide and every scored
/// query must run exactly as BIRD's own script would run it.
///
/// The check leans on SQLite's parser instead of reading the text: the statement is prepared with an
/// authorizer, a callback SQLite calls for every table, column and function the statement would touch.
/// Anything outside a short list of read actions is refused, so a write hidden inside a WITH, a column
/// reached through a view or a SELECT * all show up as what they are. The read-only connection stays
/// the real protection; this layer gives a clear refusal earlier and adds the column deny-list.
/// The one place the text is read is the join SQLite builds without asking the authorizer (UnseenRead),
/// and the one place the compiled program is read is an index that keeps rows in a denied column's order
/// (WalkedIndex).
/// </summary>
public sealed partial class QueryGuard
{
    private const int SqliteOk = 0;
    private const int SqliteDeny = 1;
    private const int SqliteRow = 100;
    private const int Pragma = 19;
    private const int Read = 20;
    private const int Select = 21;
    private const int Function = 31;
    private const int Recursive = 33;

    // Pragmas that only describe the schema, as in SELECT * FROM pragma_table_info('orders').
    private static readonly HashSet<string> SchemaPragmas = new(StringComparer.OrdinalIgnoreCase)
    {
        "table_info", "table_xinfo", "index_list", "index_info", "foreign_key_list",
    };

    // Functions that reach outside the database file. Most are not even compiled in; listed anyway.
    private static readonly HashSet<string> OutsideFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "load_extension", "readfile", "writefile", "edit", "fts3_tokenizer",
    };

    private readonly HashSet<string> denied;
    private readonly HashSet<string> deniedNames;
    private readonly HashSet<string> closedViews;
    private readonly HashSet<string> closedTables;
    private readonly Dictionary<long, string> orderedIndexes;

    /// <param name="deniedColumns">"table.column" names, case ignored, that no query may read.</param>
    public QueryGuard(IEnumerable<string> deniedColumns)
        : this(deniedColumns, [], [], new Dictionary<long, string>())
    {
    }

    /// <param name="closedViews">Views no query may read from at all, found by ReadOnlyDatabase.</param>
    /// <param name="closedTables">Tables stored in the order of a denied column, so no query may read them.</param>
    /// <param name="orderedIndexes">Indexes that keep rows in a denied column's order, by root page.</param>
    internal QueryGuard(IEnumerable<string> deniedColumns, IEnumerable<string> closedViews,
        IEnumerable<string> closedTables, IReadOnlyDictionary<long, string> orderedIndexes)
    {
        this.closedViews = new HashSet<string>(closedViews, StringComparer.OrdinalIgnoreCase);
        this.closedTables = new HashSet<string>(closedTables, StringComparer.OrdinalIgnoreCase);
        this.orderedIndexes = new Dictionary<long, string>(orderedIndexes);
        denied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in deniedColumns.Select(n => n.Trim()).Where(n => n.Length > 0))
        {
            var dot = name.IndexOf('.');
            if (dot <= 0 || dot == name.Length - 1 || name.IndexOf('.', dot + 1) >= 0)
            {
                throw new ArgumentException($"A denied column is written as table.column, got {name}.");
            }
            denied.Add(name);
        }
        deniedNames = denied.Select(n => n[(n.IndexOf('.') + 1)..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyCollection<string> DeniedColumns => denied;

    public bool IsDenied(string table, string column) => denied.Contains($"{table}.{column}");

    /// <summary>Null when the query may run; otherwise the reason, worded so the model can act on it.</summary>
    internal string? Check(sqlite3 db, string sql)
    {
        var first = FirstWord().Match(sql).Groups["word"].Value;
        if (!first.Equals("SELECT", StringComparison.OrdinalIgnoreCase) && !first.Equals("WITH", StringComparison.OrdinalIgnoreCase))
        {
            return "Only SELECT queries are allowed (a WITH before the SELECT is fine).";
        }
        if (UnseenRead(sql) is { } unseen)
        {
            return unseen;
        }

        string? refusal = null;
        raw.sqlite3_set_authorizer(db, (strdelegate_authorizer)((_, action, what, name, _, view) =>
        {
            // The authorizer names the view a read happens inside, so a closed view stays shut even for COUNT(*).
            refusal ??= view is not null && closedViews.Contains(view) ? $"The view {view} may not be read." : Refusal(action, what, name);
            return refusal is null ? SqliteOk : SqliteDeny;
        }), null);
        sqlite3_stmt? statement = null;
        sqlite3_stmt? next = null;
        try
        {
            var rc = raw.sqlite3_prepare_v2(db, sql, out statement, out var tail);
            if (refusal is not null)
            {
                return refusal;
            }
            if (rc != SqliteOk)
            {
                // A plain syntax error: running the query reports it in SQLite's own words.
                return null;
            }
            // The tail is whatever follows the first statement. Comments and blanks prepare to nothing.
            rc = raw.sqlite3_prepare_v2(db, tail, out next, out _);
            return rc != SqliteOk || next is { IsInvalid: false } ? "Only one statement is allowed." : WalkedIndex(db, sql);
        }
        finally
        {
            raw.sqlite3_set_authorizer(db, (delegate_authorizer)null!, null);
            next?.Dispose();
            statement?.Dispose();
        }
    }

    private string? Refusal(int action, string? what, string? name) => action switch
    {
        Read when what is not null && name is not null && IsDenied(what, name) => $"{what}.{name} may not be read.",
        Read when what is not null && closedTables.Contains(what) => $"The table {what} may not be read: it is stored in the order of a hidden column.",
        // ANALYZE's tables. sqlite_stat4 keeps sample rows of every index, denied columns included.
        Read when what is not null && what.StartsWith("sqlite_stat", StringComparison.OrdinalIgnoreCase) => $"{what} may not be read.",
        Read or Select or Recursive => null,
        Function when name is not null && OutsideFunctions.Contains(name) => $"The function {name} is not allowed.",
        Function => null,
        Pragma when what is not null && SchemaPragmas.Contains(what) => null,
        _ => "The query would do more than read data.",
    };

    /// <summary>
    /// SQLite writes the comparison behind JOIN ... USING and NATURAL JOIN itself and never asks the
    /// authorizer about the columns it compares, so joining employees to a list of numbers USING (salary)
    /// reads out every salary. While columns are denied, these joins are looked for in the text instead:
    /// USING on a denied column's name is refused, and so is every NATURAL JOIN. INDEXED BY is refused
    /// too: forced onto an index of a denied column, a scan hands back the rows in that column's order.
    /// </summary>
    internal string? UnseenRead(string sql)
    {
        if (deniedNames.Count == 0)
        {
            return null;
        }
        var parts = Parts(sql);
        bool IsWord(int i, string word) =>
            i < parts.Count && parts[i].Kind == PartKind.Word && parts[i].Text.Equals(word, StringComparison.OrdinalIgnoreCase);
        bool IsMark(int i, string mark) => i < parts.Count && parts[i].Kind == PartKind.Mark && parts[i].Text == mark;

        for (var i = 0; i < parts.Count; i++)
        {
            if (IsWord(i, "NATURAL"))
            {
                return "NATURAL JOIN is not allowed while some columns are hidden. Join with ON instead.";
            }
            if (IsWord(i, "INDEXED") && IsWord(i + 1, "BY"))
            {
                return "INDEXED BY is not allowed while some columns are hidden.";
            }
            if (IsWord(i, "USING") && IsMark(i + 1, "("))
            {
                for (var j = i + 2; j < parts.Count && !IsMark(j, ")"); j++)
                {
                    if (parts[j].Kind != PartKind.Mark && deniedNames.Contains(parts[j].Text))
                    {
                        return $"{parts[j].Text} may not be read, so it cannot be joined on. Join with ON instead.";
                    }
                }
            }
        }
        return null;
    }

    // Opcodes that put a cursor on a row or move it on. A COUNT(*) only opens the index and counts it.
    private static readonly HashSet<string> Positioning = new(StringComparer.Ordinal)
    {
        "Rewind", "Last", "Next", "Prev", "SeekGE", "SeekGT", "SeekLE", "SeekLT", "SeekScan", "Found", "NotFound", "NoConflict", "IfNoHope",
    };

    /// <summary>
    /// SQLite may walk an index that holds a denied column after its first one, to filter or sort on that
    /// first column, and the rows then come back in the denied column's order: the sales staff by salary.
    /// The plan's text looks the same for a COUNT(*), which reveals nothing, so the compiled program is
    /// read instead, and a query is refused only if it steps through such an index.
    /// </summary>
    private string? WalkedIndex(sqlite3 db, string sql)
    {
        if (orderedIndexes.Count == 0)
        {
            return null;
        }
        var rc = raw.sqlite3_prepare_v2(db, "EXPLAIN " + sql, out var program, out _);
        using (program)
        {
            if (rc != SqliteOk)
            {
                return null;
            }
            var cursors = new Dictionary<int, string>();
            while (raw.sqlite3_step(program) == SqliteRow)
            {
                var opcode = raw.sqlite3_column_text(program, 1).utf8_to_string();
                var cursor = raw.sqlite3_column_int(program, 2);
                if (opcode is "OpenRead" or "ReopenIdx")
                {
                    // p2 is the root page, p3 the database: 0 is the main file, the only one that can be open here.
                    if (raw.sqlite3_column_int(program, 4) == 0 && orderedIndexes.TryGetValue(raw.sqlite3_column_int64(program, 3), out var index))
                    {
                        cursors[cursor] = index;
                    }
                    else
                    {
                        cursors.Remove(cursor);
                    }
                }
                else if (Positioning.Contains(opcode) && cursors.TryGetValue(cursor, out var walked))
                {
                    return $"The query would walk the index {walked}, which keeps rows in the order of a hidden column. Write NOT INDEXED after the table name.";
                }
            }
        }
        return null;
    }

    private enum PartKind { Word, Name, Mark }

    private readonly record struct Part(PartKind Kind, string Text);

    // Bare words, quoted names and single marks, in order. Strings and comments are left out.
    private static List<Part> Parts(string sql)
    {
        var parts = new List<Part>();
        foreach (Match m in Token().Matches(sql))
        {
            if (m.Groups["word"].Success)
            {
                parts.Add(new(PartKind.Word, m.Value));
            }
            else if (m.Groups["name"].Success)
            {
                parts.Add(new(PartKind.Name, Unquote(m.Value)));
            }
            else if (m.Groups["mark"].Success)
            {
                parts.Add(new(PartKind.Mark, m.Value));
            }
        }
        return parts;
    }

    // "a""b", `a``b` and [a b] as SQLite reads them.
    private static string Unquote(string quoted)
    {
        var close = quoted[0] == '[' ? ']' : quoted[0];
        var inner = quoted.Length > 1 && quoted[^1] == close ? quoted[1..^1] : quoted[1..];
        return close == ']' ? inner : inner.Replace(new string(close, 2), close.ToString());
    }

    [GeneratedRegex("""--[^\n]*|/\*.*?(?:\*/|$)|'(?:[^']|'')*'?|(?<name>"(?:[^"]|"")*"?|`(?:[^`]|``)*`?|\[[^\]]*\]?)|(?<word>[\w$]+)|(?<mark>\S)""", RegexOptions.Singleline)]
    private static partial Regex Token();

    // The first word after any blanks and comments.
    [GeneratedRegex(@"^(?:\s|--[^\n]*(?:\n|$)|/\*.*?(?:\*/|$))*(?<word>[A-Za-z]+)", RegexOptions.Singleline)]
    private static partial Regex FirstWord();
}
