using TextToSql;

namespace Bench;

/// <summary>
/// One question against one database: prints the SQL and the first rows. Unlike a benchmark run,
/// every query goes through the guard, so only a single SELECT runs and denied columns stay unread.
/// </summary>
public static class AskCommand
{
    private const int ShownRows = 20;

    public static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        var options = new Options(args);
        var question = options.Positional.Count == 1 ? options.Positional[0] : throw new UsageException("ask takes one question, in quotes.");
        var dbId = options.Required("db");
        var hint = options.Get("hint");
        var rung = Setup.Rung(options.Get("rung", "R3"));
        var model = Setup.Model(options);
        var databases = options.Get("databases", "data");
        var guard = Setup.Guard(options);
        options.RejectUnknown();

        // Looked up as a run does, not as a file pattern: --db "*" would have opened whichever database came first.
        var path = BirdDataset.FindDatabases(databases).TryGetValue(dbId, out var found)
            ? found
            : throw new FileNotFoundException($"No {dbId}.sqlite under {databases}.");

        using var database = new ReadOnlyDatabase(path, guard);
        var agent = new SqlAgent(model, rung);
        var attempt = await agent.WriteSqlAsync(dbId, database, question, hint, ct);

        if (attempt.Sql is null)
        {
            Console.WriteLine("The model's reply had no SQL in it:");
            Console.WriteLine(attempt.Reply);
            return 1;
        }

        Console.WriteLine(attempt.Sql);
        Console.WriteLine();

        var result = database.Run(attempt.Sql, SqlAgent.CheckLimit, ShownRows);
        if (result.Outcome != QueryOutcome.Rows)
        {
            Console.WriteLine(result.Error);
            return 1;
        }
        Console.Write(TextTable.Format(result.Columns, result.Rows));
        Console.WriteLine(result.Cut ? $"first {ShownRows} rows, more not shown" : $"{result.Rows.Count} {(result.Rows.Count == 1 ? "row" : "rows")}");
        var tables = attempt.Tables is null ? "" : $", tables picked: {string.Join(", ", attempt.Tables)}";
        Console.WriteLine($"{rung}: {attempt.ModelCalls} model calls, {attempt.ModelTime.TotalSeconds:0.0} s, {attempt.Repairs} repairs{tables}");
        return 0;
    }
}
