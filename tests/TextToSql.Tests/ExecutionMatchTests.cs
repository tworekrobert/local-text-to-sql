namespace TextToSql.Tests;

public class ExecutionMatchTests
{
    private static object?[] Row(params object?[] values) => values;

    [Fact]
    public void Order_and_duplicates_do_not_matter()
    {
        var predicted = new[] { Row("Fresno", 96L), Row("Los Angeles", 412L), Row("Fresno", 96L) };
        var reference = new[] { Row("Los Angeles", 412L), Row("Fresno", 96L) };

        Assert.True(ExecutionMatch.SameRows(predicted, reference));
    }

    [Fact]
    public void Whole_floats_equal_integers_like_in_python()
    {
        Assert.True(ExecutionMatch.SameRows([Row(3.0)], [Row(3L)]));
        Assert.True(ExecutionMatch.SameRows([Row(-0.0)], [Row(0L)]));
    }

    [Fact]
    public void Fractions_and_text_never_equal_integers()
    {
        Assert.False(ExecutionMatch.SameRows([Row(3.5)], [Row(3L)]));
        Assert.False(ExecutionMatch.SameRows([Row("3")], [Row(3L)]));
    }

    [Fact]
    public void Huge_integer_is_not_the_float_it_rounds_to()
    {
        // 2^63 - 1 as a double rounds up to 2^63; Python keeps them different.
        Assert.False(ExecutionMatch.SameRows([Row(long.MaxValue)], [Row((double)long.MaxValue)]));
    }

    [Fact]
    public void Extra_column_is_a_different_row()
    {
        Assert.False(ExecutionMatch.SameRows([Row("Fresno", 96L)], [Row("Fresno")]));
    }

    [Fact]
    public void Nulls_match_nulls_only()
    {
        Assert.True(ExecutionMatch.SameRows([Row(null, "a")], [Row(null, "a")]));
        Assert.False(ExecutionMatch.SameRows([Row((object?)null)], [Row("")]));
    }

    [Fact]
    public void Text_boundaries_cannot_blur()
    {
        Assert.False(ExecutionMatch.SameRows([Row("ab", "c")], [Row("a", "bc")]));
    }

    [Fact]
    public void Two_empty_results_match()
    {
        Assert.True(ExecutionMatch.SameRows([], []));
    }
}
