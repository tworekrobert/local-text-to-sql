using System.Text.Json.Nodes;

namespace TextToSql;

/// <param name="Low">With 95 % confidence the true score is at least this, given how many questions were asked.</param>
public sealed record Accuracy(int Correct, int Total, double Low, double High)
{
    public double Percent => Total == 0 ? 0 : 100.0 * Correct / Total;
}

/// <summary>What one setup changed against another on the questions both answered.</summary>
/// <param name="ByChance">How likely a split this lopsided is if the change did nothing (exact sign test).</param>
public sealed record Change(int Shared, int Fixed, int Broken, double ByChance)
{
    public int Net => Fixed - Broken;
}

public static class RunStats
{
    private const double Z95 = 1.959963984540054;

    public static bool IsCorrect(JsonObject answer) => (string?)answer["verdict"] == "correct";

    public static Accuracy Score(IReadOnlyCollection<JsonObject> answers)
    {
        var correct = answers.Count(IsCorrect);
        var (low, high) = Wilson(correct, answers.Count);
        return new Accuracy(correct, answers.Count, low, high);
    }

    /// <summary>Questions that went from wrong to right (fixed) and from right to wrong (broken).</summary>
    public static Change Compare(IEnumerable<JsonObject> before, IEnumerable<JsonObject> after)
    {
        var earlier = before.ToDictionary(a => (int)a["question_id"]!, IsCorrect);
        int shared = 0, fixedCount = 0, broken = 0;
        foreach (var answer in after)
        {
            if (!earlier.TryGetValue((int)answer["question_id"]!, out var wasRight))
            {
                continue;
            }
            shared++;
            var isRight = IsCorrect(answer);
            if (!wasRight && isRight)
            {
                fixedCount++;
            }
            else if (wasRight && !isRight)
            {
                broken++;
            }
        }
        return new Change(shared, fixedCount, broken, SignTest(fixedCount, broken));
    }

    /// <summary>
    /// A change is clear when it is bigger than the wobble between two identical runs and one side,
    /// fixes or breaks, outweighs the other by more than chance would (fewer than 1 in 20).
    /// </summary>
    public static bool IsClear(Change change, int? noiseFlips) =>
        change.ByChance < 0.05 && (noiseFlips is null || Math.Abs(change.Net) > noiseFlips);

    /// <summary>Wilson score interval: stays inside 0..100 % and behaves on small sets, unlike p ± 2 SE.</summary>
    internal static (double Low, double High) Wilson(int correct, int total)
    {
        if (total == 0)
        {
            return (0, 0);
        }
        double n = total, p = correct / n, z2 = Z95 * Z95;
        var centre = (p + z2 / (2 * n)) / (1 + z2 / n);
        var spread = Z95 * Math.Sqrt(p * (1 - p) / n + z2 / (4 * n * n)) / (1 + z2 / n);
        return (100 * Math.Max(0, centre - spread), 100 * Math.Min(1, centre + spread));
    }

    /// <summary>Two-sided exact binomial test on the questions that changed, each side equally likely.</summary>
    internal static double SignTest(int fixedCount, int broken)
    {
        var n = fixedCount + broken;
        if (n == 0)
        {
            return 1;
        }
        var tail = 0.0;
        for (var i = 0; i <= Math.Min(fixedCount, broken); i++)
        {
            tail += Math.Exp(LogChoose(n, i) - n * Math.Log(2));
        }
        return Math.Min(1, 2 * tail);
    }

    private static double LogChoose(int n, int k)
    {
        var sum = 0.0;
        for (var i = 1; i <= k; i++)
        {
            sum += Math.Log(n - k + i) - Math.Log(i);
        }
        return sum;
    }
}
