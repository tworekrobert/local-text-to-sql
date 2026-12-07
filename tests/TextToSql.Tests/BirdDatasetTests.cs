namespace TextToSql.Tests;

public class BirdDatasetTests
{
    private const string One = """{"question_id": 0, "db_id": "california_schools", "question": "How many schools?", "evidence": "", "SQL": "SELECT COUNT(*) FROM schools", "difficulty": "simple"}""";
    private const string Two = """{"question_id": 1, "db_id": "financial", "question": "How many loans?", "evidence": null, "SQL": "SELECT COUNT(*) FROM loan", "difficulty": "moderate"}""";

    [Fact]
    public void Reads_a_json_array()
    {
        var questions = BirdDataset.ReadQuestions($"[{One},\n{Two}]");

        Assert.Equal(new[] { "california_schools", "financial" }, questions.Select(q => q.DbId));
    }

    [Fact]
    public void Reads_json_lines()
    {
        var questions = BirdDataset.ReadQuestions($"{One}\n{Two}\n");

        Assert.Equal(2, questions.Count);
        Assert.Null(questions[1].Evidence);
        Assert.Equal("SELECT COUNT(*) FROM loan", questions[1].GoldSql);
    }
}
