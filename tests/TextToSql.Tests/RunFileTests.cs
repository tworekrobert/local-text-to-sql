using System.Text.Json.Nodes;

namespace TextToSql.Tests;

public sealed class RunFileTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"run-{Guid.NewGuid():N}.jsonl");

    private static JsonObject Setup(string model = "qwen2.5-coder:14b") => new()
    {
        ["set"] = "dev-50", ["questions_file"] = "dev_20251106.json", ["rung"] = "R0", ["hints"] = true, ["model"] = model, ["digest"] = "abc",
        ["ollama"] = "0.13.0", ["prompt"] = "r0.v1", ["prompt_hash"] = "123", ["context"] = 8192,
        ["reply_limit"] = 1024, ["thinking"] = "model default", ["started"] = "today",
    };

    private static JsonObject Answer(int id) => new() { ["question_id"] = id, ["verdict"] = "correct" };

    [Fact]
    public void Reopening_continues_where_it_stopped()
    {
        var first = RunFile.OpenOrCreate(path, Setup());
        first.Append(Answer(1));
        first.Append(Answer(2));

        var second = RunFile.OpenOrCreate(path, Setup());

        Assert.True(second.IsAnswered(2));
        Assert.False(second.IsAnswered(3));
        Assert.Equal(2, second.Answers.Count);
    }

    [Fact]
    public void A_line_cut_by_a_crash_is_dropped_and_the_next_one_stays_readable()
    {
        var run = RunFile.OpenOrCreate(path, Setup());
        run.Append(Answer(1));
        File.AppendAllText(path, "{\"type\":\"answer\",\"question_id\":2,\"verd");

        var resumed = RunFile.OpenOrCreate(path, Setup());
        resumed.Append(Answer(2));

        var reread = RunFile.Read(path);
        Assert.Equal(new[] { 1, 2 }, reread.Answers.Select(a => (int)a["question_id"]!));
    }

    [Fact]
    public void A_different_setup_is_refused()
    {
        RunFile.OpenOrCreate(path, Setup());

        var error = Assert.Throws<InvalidOperationException>(() => RunFile.OpenOrCreate(path, Setup("qwen3:14b")));
        Assert.Contains("model", error.Message);
    }

    [Fact]
    public void Another_questions_file_is_refused()
    {
        RunFile.OpenOrCreate(path, Setup());
        var original = Setup();
        original["questions_file"] = "dev.json";

        var error = Assert.Throws<InvalidOperationException>(() => RunFile.OpenOrCreate(path, original));
        Assert.Contains("questions_file", error.Message);
    }

    [Fact]
    public void The_start_time_alone_does_not_count_as_a_new_setup()
    {
        RunFile.OpenOrCreate(path, Setup());
        var later = Setup();
        later["started"] = "tomorrow";

        RunFile.OpenOrCreate(path, later);
    }

    [Fact]
    public void The_same_question_cannot_be_written_twice()
    {
        var run = RunFile.OpenOrCreate(path, Setup());
        run.Append(Answer(7));

        Assert.Throws<InvalidOperationException>(() => run.Append(Answer(7)));
    }

    public void Dispose() => File.Delete(path);
}
