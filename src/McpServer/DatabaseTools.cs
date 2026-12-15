using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Server;
using TextToSql;

namespace McpServer;

/// <summary>
/// The four tools another agent gets. Every query, the agent's own included, goes through the same
/// read-only, guarded connection, so a tool call can read data but never change or leak what is denied.
/// </summary>
[McpServerToolType]
public sealed class DatabaseTools
{
    private const int ShownRows = 50;
    private static readonly TimeSpan QueryLimit = TimeSpan.FromSeconds(10);

    [McpServerTool(Name = "list_tables", ReadOnly = true), Description("Lists the tables in the database with their columns.")]
    public static Task<string> ListTables(Workspace workspace, CancellationToken ct) =>
        workspace.TakeTurnAsync(() =>
        {
            var text = new StringBuilder($"Database {workspace.Name}:\n");
            foreach (var (name, _) in workspace.Database.Tables())
            {
                text.AppendLine($"{name} ({string.Join(", ", workspace.Database.Columns(name))})");
            }
            return Task.FromResult(text.ToString());
        }, ct);

    [McpServerTool(Name = "describe_table", ReadOnly = true), Description("Shows one table's CREATE TABLE statement and a few example values per column.")]
    public static Task<string> DescribeTable(
        Workspace workspace,
        [Description("Table name, as list_tables shows it.")] string table,
        CancellationToken ct) =>
        workspace.TakeTurnAsync(() =>
        {
            var tables = workspace.Database.Tables();
            var match = tables.FirstOrDefault(t => t.Name.Equals(table, StringComparison.OrdinalIgnoreCase));
            if (match.Name is null)
            {
                return Task.FromResult($"No table called {table}. Tables: {string.Join(", ", tables.Select(t => t.Name))}.");
            }
            var values = string.Join("\n", workspace.Database.ExampleValues(match.Name));
            return Task.FromResult($"{match.Create}\n\nExample values:\n{values}");
        }, ct);

    [McpServerTool(Name = "ask", ReadOnly = true), Description(
        "Answers a question about the data in plain language: a local model writes the SQL, the server runs it " +
        "and returns the SQL with the first rows. Check the SQL before trusting the answer.")]
    public static Task<string> Ask(
        Workspace workspace,
        [Description("The question, in plain language.")] string question,
        [Description("Optional knowledge the question depends on, such as what a code or a column means.")] string? hint = null,
        CancellationToken ct = default) =>
        workspace.TakeTurnAsync(async () =>
        {
            if (workspace.Agent is null)
            {
                return "This server was started without --model, so it cannot write SQL. Use run_query with your own query.";
            }
            Attempt attempt;
            try
            {
                attempt = await workspace.Agent.WriteSqlAsync(workspace.Name, workspace.Database, question, hint, ct);
            }
            catch (HttpRequestException ex)
            {
                // Left to the SDK, the caller would only see "An error occurred invoking 'ask'."
                return $"Ollama did not answer ({ex.Message}). Is it running? Try: ollama serve";
            }
            catch (InvalidOperationException ex)
            {
                // The model named with --model is not pulled, or Ollama refused the request.
                return ex.Message;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Not the caller cancelling: the HTTP client gave up waiting for the model.
                return $"The model took longer than {LocalModel.CallLimit.TotalMinutes:0} minutes and was stopped.";
            }
            if (attempt.Sql is null)
            {
                return "The model did not write a query for this question.";
            }
            // From R3 up the agent has already run this query under CheckLimit; a shorter limit here could stop an answer it accepted.
            return $"{attempt.Sql}\n\n{Rows(workspace.Database.Run(attempt.Sql, SqlAgent.CheckLimit, ShownRows), SqlAgent.CheckLimit)}";
        }, ct);

    [McpServerTool(Name = "run_query", ReadOnly = true), Description(
        "Runs one SELECT query and returns the first rows. Anything that writes, attaches files or reads a denied column is refused.")]
    public static Task<string> RunQuery(
        Workspace workspace,
        [Description("A single SQLite SELECT statement.")] string sql,
        CancellationToken ct) =>
        workspace.TakeTurnAsync(() => Task.FromResult(Rows(workspace.Database.Run(sql, QueryLimit, ShownRows), QueryLimit)), ct);

    private static string Rows(QueryResult result, TimeSpan limit) => result.Outcome switch
    {
        QueryOutcome.Refused => $"Refused: {result.Error}",
        QueryOutcome.TimedOut => $"Stopped: the query ran longer than {limit.TotalSeconds:0} seconds.",
        QueryOutcome.Error => $"SQLite error: {result.Error}",
        _ => TextTable.Format(result.Columns, result.Rows)
             + (result.Cut ? $"first {ShownRows} rows, more not shown" : $"{result.Rows.Count} {(result.Rows.Count == 1 ? "row" : "rows")}"),
    };
}
