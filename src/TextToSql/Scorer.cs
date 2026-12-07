namespace TextToSql;

public enum Verdict { Correct, Wrong, PredictionFailed, ReferenceFailed }

/// <param name="Error">SQLite's message when a query failed or ran out of time.</param>
public sealed record Score(Verdict Verdict, string? Error, int PredictedRows);

/// <summary>
/// Scores one prediction the way BIRD's evaluation.py does: run the prediction, then the reference,
/// inside one shared 30-second budget, and compare the row sets. Any error or timeout scores as wrong.
/// </summary>
public static class Scorer
{
    public static readonly TimeSpan OfficialBudget = TimeSpan.FromSeconds(30);

    public static Score Run(ReadOnlyDatabase database, string predictedSql, string referenceSql) =>
        Run(database, predictedSql, referenceSql, OfficialBudget);

    public static Score Run(ReadOnlyDatabase database, string predictedSql, string referenceSql, TimeSpan budget)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var predicted = database.Run(predictedSql, budget, maxRows: null);
        if (predicted.Outcome != QueryOutcome.Rows)
        {
            return new Score(Verdict.PredictionFailed, predicted.Error, 0);
        }

        var left = budget - clock.Elapsed;
        if (left <= TimeSpan.Zero)
        {
            return new Score(Verdict.PredictionFailed, "No time left for the reference query.", predicted.Rows.Count);
        }
        var reference = database.Run(referenceSql, left, maxRows: null);
        if (reference.Outcome != QueryOutcome.Rows)
        {
            // Counted as wrong, as in the official script, but kept apart so a broken reference is visible.
            return new Score(Verdict.ReferenceFailed, reference.Error, predicted.Rows.Count);
        }

        var verdict = ExecutionMatch.SameRows(predicted.Rows, reference.Rows) ? Verdict.Correct : Verdict.Wrong;
        return new Score(verdict, null, predicted.Rows.Count);
    }
}
