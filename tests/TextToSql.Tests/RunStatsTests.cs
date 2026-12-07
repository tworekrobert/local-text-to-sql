using System.Text.Json.Nodes;

namespace TextToSql.Tests;

public class RunStatsTests
{
    private static JsonObject Answer(int id, bool right) =>
        new() { ["question_id"] = id, ["verdict"] = right ? "correct" : "wrong" };

    [Fact]
    public void Counts_fixed_and_broken_only_on_shared_questions()
    {
        var before = new[] { Answer(1, false), Answer(2, true), Answer(3, true), Answer(4, false) };
        var after = new[] { Answer(1, true), Answer(2, false), Answer(3, true), Answer(9, true) };

        var change = RunStats.Compare(before, after);

        Assert.Equal(3, change.Shared);
        Assert.Equal(1, change.Fixed);
        Assert.Equal(1, change.Broken);
        Assert.Equal(0, change.Net);
    }

    [Fact]
    public void Sign_test_matches_hand_worked_values()
    {
        // 9 fixed, 1 broken: P(<= 1 of 10) = 11/1024, doubled.
        Assert.Equal(22.0 / 1024, RunStats.SignTest(9, 1), 10);
        Assert.Equal(1.0, RunStats.SignTest(5, 5));
        Assert.Equal(1.0, RunStats.SignTest(0, 0));
    }

    [Fact]
    public void Sign_test_stays_finite_on_the_full_dev_set()
    {
        // Exact value from Python: 2 * sum(comb(1300, i) for i in range(601)) / 2**1300
        Assert.Equal(0.0060158, RunStats.SignTest(700, 600), 7);
    }

    [Fact]
    public void Wilson_interval_matches_a_known_value_and_stays_in_range()
    {
        var (low, high) = RunStats.Wilson(167, 300);
        // Same as statsmodels' proportion_confint(167, 300, method="wilson").
        Assert.Equal(50.009, low, 3);
        Assert.Equal(61.181, high, 3);

        var (zeroLow, _) = RunStats.Wilson(0, 10);
        var (_, fullHigh) = RunStats.Wilson(10, 10);
        Assert.Equal(0, zeroLow, 9);
        Assert.Equal(100, fullHigh, 9);
    }

    [Fact]
    public void A_change_inside_the_noise_is_not_clear()
    {
        var strong = new Change(300, 30, 5, RunStats.SignTest(30, 5));

        Assert.True(RunStats.IsClear(strong, noiseFlips: 10));
        Assert.False(RunStats.IsClear(strong, noiseFlips: 25));
        Assert.False(RunStats.IsClear(new Change(300, 6, 4, RunStats.SignTest(6, 4)), noiseFlips: null));
    }
}
