namespace TextToSql.Tests;

public class PromptTemplateTests
{
    [Fact]
    public void Fills_every_gap_once()
    {
        var template = new PromptTemplate("t.v1", "Schema:\n{{schema}}\nQ: {{question}}");

        var text = template.Fill(new Dictionary<string, string>
        {
            ["schema"] = "CREATE TABLE a (note TEXT DEFAULT '{{question}}');",
            ["question"] = "How many?",
        });

        Assert.Equal("Schema:\nCREATE TABLE a (note TEXT DEFAULT '{{question}}');\nQ: How many?", text);
    }

    [Fact]
    public void Refuses_missing_or_unknown_values()
    {
        var template = new PromptTemplate("t.v1", "{{schema}} {{question}}");

        Assert.Throws<ArgumentException>(() => template.Fill(new Dictionary<string, string> { ["schema"] = "x" }));
        Assert.Throws<ArgumentException>(() => template.Fill(new Dictionary<string, string>
        {
            ["schema"] = "x", ["question"] = "y", ["hint"] = "z",
        }));
    }

    [Fact]
    public void Hash_follows_the_text()
    {
        Assert.Equal(new PromptTemplate("a", "same").Hash, new PromptTemplate("b", "same").Hash);
        Assert.NotEqual(new PromptTemplate("a", "same").Hash, new PromptTemplate("a", "same ").Hash);
    }

    [Fact]
    public void Line_endings_do_not_change_the_text_or_the_hash()
    {
        var unix = new PromptTemplate("a", "Hint: {{hint}}\nQuestion: {{question}}\n");
        var windows = new PromptTemplate("a", "Hint: {{hint}}\r\nQuestion: {{question}}\r\n");
        var values = new Dictionary<string, string> { ["hint"] = "H", ["question"] = "Q" };

        Assert.Equal(unix.Hash, windows.Hash);
        Assert.Equal(unix.Fill(values), windows.Fill(values));
    }

    [Fact]
    public void Prompts_are_the_ones_behind_the_published_runs()
    {
        // The hashes in the headers of runs/final. If a prompt file changes, its version should too.
        Assert.Equal("3586dadfdcd5", PromptTemplate.Load("r0.v1").Hash);
        Assert.Equal("1b7ec264278f", PromptTemplate.Load("r1.v1").Hash);
        Assert.Equal("1dc646d1a231", PromptTemplate.CombinedHash(
            [PromptTemplate.Load("r1.v1"), PromptTemplate.Load("r2-tables.v1"), PromptTemplate.Load("r3-repair.v1")]));
    }

    [Fact]
    public void R0_prompt_is_in_the_build()
    {
        var r0 = PromptTemplate.Load("r0.v1");

        var text = r0.Fill(new Dictionary<string, string> { ["schema"] = "S", ["question"] = "Q", ["hint"] = "H" });

        Assert.Contains("Question: Q", text);
    }
}
