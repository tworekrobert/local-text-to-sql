using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace TextToSql.Tests;

public sealed class ReadOnlyDatabaseTests : IDisposable
{
    private const string Forever = "WITH RECURSIVE n(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM n) SELECT COUNT(*) FROM n";
    private static readonly TimeSpan Plenty = TimeSpan.FromSeconds(10);

    private readonly string path = Path.Combine(Path.GetTempPath(), $"schools-{Guid.NewGuid():N}.sqlite");
    private readonly ReadOnlyDatabase database;

    public ReadOnlyDatabaseTests()
    {
        using (var writer = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            writer.Open();
            using var command = writer.CreateCommand();
            command.CommandText = """
                CREATE TABLE schools (CDSCode TEXT PRIMARY KEY, County TEXT, Enrollment INTEGER, FreeMealRate REAL);
                INSERT INTO schools VALUES ('01', 'Fresno', 400, 0.91), ('02', 'Fresno', 120, 0.35),
                                           ('03', 'Los Angeles', 900, 0.82), ('04', 'Kern', NULL, NULL);
                """;
            command.ExecuteNonQuery();
        }
        database = new ReadOnlyDatabase(path);
    }

    [Fact]
    public void Returns_rows_with_their_sqlite_types()
    {
        var result = database.Run("SELECT County, Enrollment, FreeMealRate FROM schools WHERE CDSCode IN ('01', '04') ORDER BY CDSCode", Plenty, null);

        Assert.Equal(QueryOutcome.Rows, result.Outcome);
        Assert.Equal(new[] { "County", "Enrollment", "FreeMealRate" }, result.Columns);
        Assert.Equal(new object?[] { "Fresno", 400L, 0.91 }, result.Rows[0]);
        Assert.Equal(new object?[] { "Kern", null, null }, result.Rows[1]);
    }

    [Theory]
    [InlineData("DELETE FROM schools")]
    [InlineData("UPDATE schools SET County = 'x'")]
    [InlineData("CREATE TABLE notes (x TEXT)")]
    [InlineData("DROP TABLE schools")]
    public void Writes_are_refused_by_sqlite_itself(string sql)
    {
        var result = database.Run(sql, Plenty, null);

        Assert.Equal(QueryOutcome.Error, result.Outcome);
        Assert.Equal(4L, database.Run("SELECT COUNT(*) FROM schools", Plenty, null).Rows[0][0]);
    }

    [Fact]
    public void A_query_that_never_ends_is_stopped_on_time()
    {
        var clock = Stopwatch.StartNew();

        var result = database.Run(Forever, TimeSpan.FromMilliseconds(300), null);

        Assert.Equal(QueryOutcome.TimedOut, result.Outcome);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0.2, 3);
    }

    [Fact]
    public void The_next_query_after_a_timeout_runs_normally()
    {
        database.Run(Forever, TimeSpan.FromMilliseconds(100), null);

        Assert.Equal(QueryOutcome.Rows, database.Run("SELECT 1", Plenty, null).Outcome);
    }

    [Fact]
    public void Row_cap_cuts_and_says_so()
    {
        var capped = database.Run("SELECT CDSCode FROM schools", Plenty, 2);
        var exact = database.Run("SELECT CDSCode FROM schools", Plenty, 4);

        Assert.Equal(2, capped.Rows.Count);
        Assert.True(capped.Cut);
        Assert.False(exact.Cut);
    }

    [Fact]
    public void Two_statements_fail_like_in_python()
    {
        Assert.Equal(QueryOutcome.Error, database.Run("SELECT 1; SELECT 2", Plenty, null).Outcome);
        Assert.Equal(QueryOutcome.Rows, database.Run("SELECT 1;", Plenty, null).Outcome);
    }

    [Fact]
    public void Double_quoted_text_is_a_string_like_in_python()
    {
        var result = database.Run("SELECT CDSCode FROM schools WHERE County = \"Fresno\"", Plenty, null);

        Assert.Equal(QueryOutcome.Rows, result.Outcome);
        Assert.Equal(2, result.Rows.Count);
    }

    [Fact]
    public void A_one_row_subquery_in_a_join_is_computed_once()
    {
        var plan = database.Run(
            "EXPLAIN QUERY PLAN SELECT s.County FROM schools AS s INNER JOIN (SELECT MAX(Enrollment) AS top FROM schools) AS t ON s.Enrollment = t.top",
            Plenty, null);

        var steps = plan.Rows.Select(r => (string)r[3]!).ToList();
        Assert.Contains("MATERIALIZE t", steps);
        Assert.DoesNotContain("CO-ROUTINE t", steps);
    }

    [Fact]
    public void Schema_text_is_the_create_statements()
    {
        Assert.StartsWith("CREATE TABLE schools", database.SchemaText());
    }

    [Fact]
    public void Scorer_marks_the_same_rows_correct_and_others_wrong()
    {
        const string reference = "SELECT County FROM schools WHERE FreeMealRate > 0.8";

        Assert.Equal(Verdict.Correct, Scorer.Run(database, "SELECT DISTINCT County FROM schools WHERE FreeMealRate > 0.8 ORDER BY 1 DESC", reference).Verdict);
        Assert.Equal(Verdict.Wrong, Scorer.Run(database, "SELECT County FROM schools", reference).Verdict);
        Assert.Equal(Verdict.PredictionFailed, Scorer.Run(database, "SELECT Countyy FROM schools", reference).Verdict);
        Assert.Equal(Verdict.ReferenceFailed, Scorer.Run(database, "SELECT 1", "SELECT nope FROM schools").Verdict);
    }

    public void Dispose()
    {
        database.Dispose();
        File.Delete(path);
    }
}
