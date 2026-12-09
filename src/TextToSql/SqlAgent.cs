using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace TextToSql;

/// <summary>The ablation ladder. Each rung keeps everything below it and adds one technique.</summary>
public enum Rung
{
    /// <summary>Full schema, question, hint, one answer.</summary>
    R0,

    /// <summary>Plus example values for every column.</summary>
    R1,

    /// <summary>Plus asking first which tables the question needs; only those go into the SQL prompt.</summary>
    R2,

    /// <summary>Plus running the query and handing errors or empty results back for repair, twice at most.</summary>
    R3,

    /// <summary>Plus several candidates, one at temperature 0 and the rest sampled; the result most of them return wins.</summary>
    R4,
}

/// <param name="Tables">Tables the model picked at R2 and up; null when the full schema was used.</param>
/// <param name="PromptTokens">The longest prompt of any call, to spot a prompt that filled the context.</param>
/// <param name="Repairs">Repair calls across all candidates.</param>
/// <param name="Votes">How many candidates returned the chosen result (R4); 1 below R4.</param>
public sealed record Attempt(
    string? Sql, string Reply, TimeSpan ModelTime, int ModelCalls, long? PromptTokens, long? ReplyTokens,
    IReadOnlyList<string>? Tables = null, int Repairs = 0, int Candidates = 1, int Votes = 1);

/// <summary>
/// Turns a question into SQL. The model only ever proposes text; this class decides what the model
/// sees, runs its query in the sandbox and decides what happens next.
/// </summary>
public sealed partial class SqlAgent
{
    public const int CandidateCount = 5;
    public const float SampleTemperature = 0.7f;
    private const int MaxRepairs = 2;
    private const int VoteRowLimit = 10_000;
    /// <summary>How long a query may run when the agent checks it. Showing the answer should allow the same.</summary>
    public static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(30);

    private readonly LocalModel model;
    private readonly Rung rung;
    private readonly long seed;
    private readonly PromptTemplate writePrompt;
    private readonly PromptTemplate? tablesPrompt;
    private readonly PromptTemplate? repairPrompt;
    private readonly Dictionary<string, Schema> schemas = new(StringComparer.Ordinal);

    private sealed record Schema(IReadOnlyList<(string Name, string Create)> Tables, Dictionary<string, IReadOnlyList<string>> Examples);

    /// <param name="seed">First seed of the sampled candidates at R4; candidate i uses seed + i.</param>
    public SqlAgent(LocalModel model, Rung rung, long seed = 1)
    {
        this.model = model;
        this.rung = rung;
        this.seed = seed;
        writePrompt = PromptTemplate.Load(rung == Rung.R0 ? "r0.v1" : "r1.v1");
        tablesPrompt = rung >= Rung.R2 ? PromptTemplate.Load("r2-tables.v1") : null;
        repairPrompt = rung >= Rung.R3 ? PromptTemplate.Load("r3-repair.v1") : null;
    }

    /// <summary>Every prompt file this rung uses, so a run file can name exactly what produced it.</summary>
    public IReadOnlyList<PromptTemplate> Prompts =>
        new[] { writePrompt, tablesPrompt, repairPrompt }.OfType<PromptTemplate>().ToList();

    public async Task<Attempt> WriteSqlAsync(string dbId, ReadOnlyDatabase database, string question, string? hint, CancellationToken ct)
    {
        var schema = Load(dbId, database);
        hint = string.IsNullOrWhiteSpace(hint) ? "none" : hint.Trim();
        question = question.Trim();
        var calls = new List<ModelReply>();

        var tables = schema.Tables.Select(t => t.Name).ToList();
        IReadOnlyList<string>? picked = null;
        if (tablesPrompt is not null)
        {
            var reply = await model.AskAsync(tablesPrompt.Fill(Gaps(schema, tables, question, hint)), ct);
            calls.Add(reply);
            var named = PickedTables(reply.Text, tables);
            if (named.Count > 0)
            {
                picked = named;
                tables = named.ToList();
            }
        }

        var prompt = writePrompt.Fill(Gaps(schema, tables, question, hint));
        var count = rung >= Rung.R4 ? CandidateCount : 1;
        var candidates = new List<Candidate>();
        for (var i = 0; i < count; i++)
        {
            var sampling = i == 0 ? null : new Sampling(SampleTemperature, seed + i);
            candidates.Add(await WriteAndRepairAsync(prompt, database, sampling, calls, ct));
        }
        var (chosen, votes) = count == 1 ? (candidates[0], 1) : Vote(candidates, database);

        return new Attempt(
            chosen.Sql,
            chosen.Reply,
            TimeSpan.FromTicks(calls.Sum(c => c.Took.Ticks)),
            calls.Count,
            calls.Max(c => c.PromptTokens),
            calls.Sum(c => c.ReplyTokens ?? 0),
            picked,
            candidates.Sum(c => c.Repairs),
            candidates.Count,
            votes);
    }

    private sealed record Candidate(string? Sql, string Reply, int Repairs);

    private async Task<Candidate> WriteAndRepairAsync(string prompt, ReadOnlyDatabase database, Sampling? sampling, List<ModelReply> calls, CancellationToken ct)
    {
        var conversation = new List<ChatMessage> { new(ChatRole.User, prompt) };
        var answer = await model.AskAsync(conversation, ct, sampling);
        calls.Add(answer);
        var sql = SqlExtractor.Extract(answer.Text);

        var repairs = 0;
        while (repairPrompt is not null && repairs < MaxRepairs && Problem(sql, database) is { } problem)
        {
            conversation.Add(new ChatMessage(ChatRole.Assistant, answer.Text));
            conversation.Add(new ChatMessage(ChatRole.User, repairPrompt.Fill(new Dictionary<string, string> { ["problem"] = problem })));
            answer = await model.AskAsync(conversation, ct, sampling);
            calls.Add(answer);
            repairs++;
            // A repair reply with no SQL in it keeps the last query that had some.
            sql = SqlExtractor.Extract(answer.Text) ?? sql;
        }
        return new Candidate(sql, answer.Text, repairs);
    }

    /// <summary>
    /// Groups candidates by the rows their query returns and keeps the biggest group. A tie goes to the
    /// group holding the earliest candidate, so the temperature-0 answer wins unless outvoted.
    /// Candidates whose query fails or returns nothing do not vote; if none can, the first one stands.
    /// </summary>
    private static (Candidate Chosen, int Votes) Vote(List<Candidate> candidates, ReadOnlyDatabase database)
    {
        var groups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].Sql is not { } sql)
            {
                continue;
            }
            var result = database.Run(sql, CheckLimit, VoteRowLimit);
            if (result.Outcome != QueryOutcome.Rows || result.Rows.Count == 0)
            {
                continue;
            }
            var key = (result.Cut ? "cut\n" : "") + ExecutionMatch.ResultKey(result.Rows);
            if (!groups.TryGetValue(key, out var members))
            {
                groups[key] = members = [];
            }
            members.Add(i);
        }
        if (groups.Count == 0)
        {
            return (candidates[0], 0);
        }
        var winner = groups.Values.OrderByDescending(g => g.Count).ThenBy(g => g[0]).First();
        return (candidates[winner[0]], winner.Count);
    }

    private Dictionary<string, string> Gaps(Schema schema, IReadOnlyCollection<string> tables, string question, string hint)
    {
        var gaps = new Dictionary<string, string>
        {
            ["schema"] = string.Join("\n\n", schema.Tables.Where(t => tables.Contains(t.Name)).Select(t => t.Create)),
            ["question"] = question,
            ["hint"] = hint,
        };
        if (rung >= Rung.R1)
        {
            gaps["examples"] = string.Join("\n", schema.Tables.Where(t => tables.Contains(t.Name)).SelectMany(t => schema.Examples[t.Name]));
        }
        return gaps;
    }

    private Schema Load(string dbId, ReadOnlyDatabase database)
    {
        if (!schemas.TryGetValue(dbId, out var schema))
        {
            var tables = database.Tables();
            var examples = rung >= Rung.R1
                ? tables.ToDictionary(t => t.Name, t => database.ExampleValues(t.Name), StringComparer.Ordinal)
                : new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            schema = new Schema(tables, examples);
            schemas[dbId] = schema;
        }
        return schema;
    }

    /// <summary>What to tell the model about its query, or null when the query ran and returned rows.</summary>
    private static string? Problem(string? sql, ReadOnlyDatabase database)
    {
        if (sql is null)
        {
            return "The reply had no SQL query in it.";
        }
        var result = database.Run(sql, CheckLimit, maxRows: 1);
        return result.Outcome switch
        {
            QueryOutcome.Error => $"SQLite error: {result.Error}",
            QueryOutcome.Refused => $"The query was refused: {result.Error}",
            QueryOutcome.TimedOut => $"The query was stopped after {CheckLimit.TotalSeconds:0} seconds.",
            _ when result.Rows.Count == 0 => "The query returned no rows.",
            _ => null,
        };
    }

    /// <summary>Table names from the selection reply that exist in the schema, in schema spelling, without repeats.</summary>
    internal static IReadOnlyList<string> PickedTables(string reply, IReadOnlyList<string> known)
    {
        var fence = TextFence().Match(reply);
        var text = fence.Success ? fence.Groups[1].Value : reply;
        var picked = new List<string>();
        foreach (var raw in text.Split(['\n', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            var name = raw.Trim().TrimStart('-', '*', ' ').Trim('`', '"', '\'', '[', ']', ' ', '.');
            var match = known.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
            if (match is not null && !picked.Contains(match))
            {
                picked.Add(match);
            }
        }
        return picked;
    }

    [GeneratedRegex(@"```[^\n`]*\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex TextFence();
}
