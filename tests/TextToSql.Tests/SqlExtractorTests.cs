namespace TextToSql.Tests;

public class SqlExtractorTests
{
    [Fact]
    public void Takes_the_sql_block()
    {
        var reply = "Here it is:\n```sql\nSELECT COUNT(*) FROM schools;\n```\nThis counts schools.";

        Assert.Equal("SELECT COUNT(*) FROM schools;", SqlExtractor.Extract(reply));
    }

    [Fact]
    public void Prefers_a_block_marked_sql_over_an_unmarked_one()
    {
        var reply = "```\nschools(County, CDSCode)\n```\n```sqlite\nSELECT County FROM schools\n```";

        Assert.Equal("SELECT County FROM schools", SqlExtractor.Extract(reply));
    }

    [Fact]
    public void Ignores_reasoning_before_the_answer()
    {
        var reply = "<think>\nMaybe ```sql\nSELECT 1\n``` is enough?\n</think>\n```sql\nSELECT 2\n```";

        Assert.Equal("SELECT 2", SqlExtractor.Extract(reply));
    }

    [Fact]
    public void Accepts_a_bare_query()
    {
        Assert.Equal("WITH t AS (SELECT 1) SELECT * FROM t", SqlExtractor.Extract("  WITH t AS (SELECT 1) SELECT * FROM t \n"));
    }

    [Fact]
    public void Prose_without_a_query_gives_nothing()
    {
        Assert.Null(SqlExtractor.Extract("I cannot answer this from the schema."));
        Assert.Null(SqlExtractor.Extract("```sql\n\n```"));
    }
}
