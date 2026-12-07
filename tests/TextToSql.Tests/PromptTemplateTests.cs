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
    public void R0_prompt_is_in_the_build()
    {
        var r0 = PromptTemplate.Load("r0.v1");

        var text = r0.Fill(new Dictionary<string, string> { ["schema"] = "S", ["question"] = "Q", ["hint"] = "H" });

        Assert.Contains("Question: Q", text);
    }
}
