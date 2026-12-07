using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;

namespace TextToSql.Tests;

public sealed class SqlAgentTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"agent-{Guid.NewGuid():N}.sqlite");
    private readonly ReadOnlyDatabase database;

    public SqlAgentTests()
    {
        using (var writer = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            writer.Open();
            using var command = writer.CreateCommand();
            command.CommandText = """
                CREATE TABLE schools (CDSCode TEXT PRIMARY KEY, County TEXT);
                CREATE TABLE frpm (CDSCode TEXT REFERENCES schools (CDSCode), FreeMealRate REAL);
                INSERT INTO schools VALUES ('01', 'Fresno'), ('02', 'Kern');
                INSERT INTO frpm VALUES ('01', 0.91), ('02', 0.35);
                """;
            command.ExecuteNonQuery();
        }
        database = new ReadOnlyDatabase(path);
    }

    /// <summary>Answers with the given replies in order and keeps every conversation it was sent.</summary>
    private sealed class ScriptedChat(params string[] replies) : IChatClient
    {
        private readonly Queue<string> queue = new(replies);

        public List<List<ChatMessage>> Sent { get; } = [];

        public List<ChatOptions?> Options { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Sent.Add(messages.ToList());
            Options.Add(options);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, queue.Dequeue())));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private static string Sql(string query) => $"```sql\n{query}\n```";

    private async Task<(Attempt Attempt, ScriptedChat Chat)> Ask(Rung rung, params string[] replies)
    {
        var chat = new ScriptedChat(replies);
        var agent = new SqlAgent(new LocalModel(chat, "scripted", 8192, 1024, null), rung, seed: 40);
        var attempt = await agent.WriteSqlAsync("schools", database, "Which county has the highest free meal rate?", null, CancellationToken.None);
        return (attempt, chat);
    }

    [Fact]
    public async Task R0_sends_the_full_schema_and_nothing_else()
    {
        var (attempt, chat) = await Ask(Rung.R0, Sql("SELECT County FROM schools"));

        var prompt = chat.Sent.Single().Single().Text;
        Assert.Contains("CREATE TABLE schools", prompt);
        Assert.Contains("CREATE TABLE frpm", prompt);
        Assert.DoesNotContain("Example values", prompt);
        Assert.Contains("Hint: none", prompt);
        Assert.Equal("SELECT County FROM schools", attempt.Sql);
        Assert.Equal(1, attempt.ModelCalls);
    }

    [Fact]
    public async Task R1_adds_example_values_from_the_data()
    {
        var (_, chat) = await Ask(Rung.R1, Sql("SELECT County FROM schools"));

        var prompt = chat.Sent.Single().Single().Text;
        Assert.Contains("schools.County: 'Fresno', 'Kern'", prompt);
        Assert.Contains("frpm.FreeMealRate: 0.91, 0.35", prompt);
    }

    [Fact]
    public async Task R2_sends_only_the_tables_the_model_picked()
    {
        var (attempt, chat) = await Ask(Rung.R2, "```text\nfrpm\n```", Sql("SELECT MAX(FreeMealRate) FROM frpm"));

        var sqlPrompt = chat.Sent[1].Single().Text;
        Assert.Contains("CREATE TABLE frpm", sqlPrompt);
        Assert.DoesNotContain("CREATE TABLE schools", sqlPrompt);
        Assert.DoesNotContain("schools.County", sqlPrompt);
        Assert.Equal(new[] { "frpm" }, attempt.Tables);
        Assert.Equal(2, attempt.ModelCalls);
    }

    [Fact]
    public async Task R2_falls_back_to_the_full_schema_when_no_real_table_is_named()
    {
        var (attempt, chat) = await Ask(Rung.R2, "```text\nmeals\n```", Sql("SELECT 1"));

        Assert.Contains("CREATE TABLE schools", chat.Sent[1].Single().Text);
        Assert.Null(attempt.Tables);
    }

    [Fact]
    public async Task R3_hands_the_error_back_and_keeps_the_repaired_query()
    {
        var (attempt, chat) = await Ask(Rung.R3,
            "```text\nschools\nfrpm\n```",
            Sql("SELECT Countyy FROM schools"),
            Sql("SELECT s.County FROM schools AS s JOIN frpm AS f ON f.CDSCode = s.CDSCode ORDER BY f.FreeMealRate DESC LIMIT 1"));

        var repair = chat.Sent[2];
        Assert.Equal(3, repair.Count);
        Assert.Contains("SELECT Countyy FROM schools", repair[1].Text);
        Assert.Contains("SQLite error", repair[2].Text);
        Assert.StartsWith("SELECT s.County", attempt.Sql);
        Assert.Equal(1, attempt.Repairs);
        Assert.Equal(3, attempt.ModelCalls);
    }

    [Fact]
    public async Task R3_stops_after_two_repairs_and_keeps_the_last_query()
    {
        var (attempt, chat) = await Ask(Rung.R3,
            "```text\nschools\n```",
            Sql("SELECT County FROM schools WHERE County = 'Nowhere'"),
            Sql("SELECT County FROM schools WHERE County = 'Still nowhere'"),
            Sql("SELECT County FROM schools WHERE County = 'Last try'"));

        Assert.Contains("returned no rows", chat.Sent[2].Last().Text);
        Assert.Equal(2, attempt.Repairs);
        Assert.Equal(4, attempt.ModelCalls);
        Assert.Contains("Last try", attempt.Sql);
    }

    [Fact]
    public async Task R3_does_not_repair_a_query_that_returned_rows()
    {
        var (attempt, _) = await Ask(Rung.R3, "```text\nschools\n```", Sql("SELECT County FROM schools"));

        Assert.Equal(0, attempt.Repairs);
        Assert.Equal(2, attempt.ModelCalls);
    }

    [Fact]
    public async Task R4_keeps_the_result_most_candidates_return()
    {
        var (attempt, chat) = await Ask(Rung.R4,
            "```text\nschools\n```",
            Sql("SELECT County FROM schools WHERE CDSCode = '01'"),
            Sql("SELECT County FROM schools WHERE CDSCode = '02'"),
            Sql("SELECT County FROM schools WHERE County = 'Kern'"),
            Sql("SELECT County FROM schools WHERE County LIKE 'K%'"),
            Sql("SELECT CDSCode FROM schools"));

        Assert.Equal("SELECT County FROM schools WHERE CDSCode = '02'", attempt.Sql);
        Assert.Equal(3, attempt.Votes);
        Assert.Equal(5, attempt.Candidates);
        Assert.Equal(6, attempt.ModelCalls);
    }

    [Fact]
    public async Task R4_tie_goes_to_the_temperature_zero_answer()
    {
        var (attempt, _) = await Ask(Rung.R4,
            "```text\nschools\n```",
            Sql("SELECT County FROM schools WHERE CDSCode = '01'"),
            Sql("SELECT County FROM schools WHERE CDSCode = '02'"),
            Sql("SELECT County FROM schools WHERE County = 'Fresno'"),
            Sql("SELECT County FROM schools WHERE County = 'Kern'"),
            Sql("SELECT nothing FROM schools"),
            Sql("SELECT nothing FROM schools"),
            Sql("SELECT nothing FROM schools"));

        Assert.Equal("SELECT County FROM schools WHERE CDSCode = '01'", attempt.Sql);
        Assert.Equal(2, attempt.Votes);
    }

    [Fact]
    public async Task R4_samples_with_fixed_seeds_after_one_answer_at_temperature_zero()
    {
        var (_, chat) = await Ask(Rung.R4,
            "```text\nschools\n```",
            Sql("SELECT 1"), Sql("SELECT 1"), Sql("SELECT 1"), Sql("SELECT 1"), Sql("SELECT 1"));

        var writes = chat.Options.Skip(1).ToList();
        Assert.Equal(0f, writes[0]!.Temperature);
        Assert.Null(writes[0]!.Seed);
        Assert.Equal(new float?[] { 0.7f, 0.7f, 0.7f, 0.7f }, writes.Skip(1).Select(o => o!.Temperature));
        Assert.Equal(new long?[] { 41, 42, 43, 44 }, writes.Skip(1).Select(o => o!.Seed));
    }

    [Fact]
    public void Picked_tables_are_read_loosely_but_matched_strictly()
    {
        var known = new[] { "schools", "frpm", "satscores" };

        var picked = SqlAgent.PickedTables("Tables:\n```\n- `Schools`\n* frpm, FRPM\nsatscores.\nmeals\n```", known);

        Assert.Equal(new[] { "schools", "frpm", "satscores" }, picked);
    }

    public void Dispose()
    {
        database.Dispose();
        File.Delete(path);
    }
}
