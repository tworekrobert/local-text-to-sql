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
/// </summary>
public sealed partial class QueryGuard
{
    private const int SqliteOk = 0;
    private const int SqliteDeny = 1;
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

    /// <param name="deniedColumns">"table.column" names, case ignored, that no query may read.</param>
    public QueryGuard(IEnumerable<string> deniedColumns)
    {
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

        string? refusal = null;
        raw.sqlite3_set_authorizer(db, (strdelegate_authorizer)((_, action, what, name, _, _) =>
        {
            refusal ??= Refusal(action, what, name);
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
            return rc != SqliteOk || next is { IsInvalid: false } ? "Only one statement is allowed." : null;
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
        // ANALYZE's tables. sqlite_stat4 keeps sample rows of every index, denied columns included.
        Read when what is not null && what.StartsWith("sqlite_stat", StringComparison.OrdinalIgnoreCase) => $"{what} may not be read.",
        Read or Select or Recursive => null,
        Function when name is not null && OutsideFunctions.Contains(name) => $"The function {name} is not allowed.",
        Function => null,
        Pragma when what is not null && SchemaPragmas.Contains(what) => null,
        _ => "The query would do more than read data.",
    };

    // The first word after any blanks and comments.
    [GeneratedRegex(@"^(?:\s|--[^\n]*(?:\n|$)|/\*.*?(?:\*/|$))*(?<word>[A-Za-z]+)", RegexOptions.Singleline)]
    private static partial Regex FirstWord();
}
