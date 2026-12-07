using System.Diagnostics;
using TextToSql;

namespace Bench;

/// <summary>
/// Runs every reference query against the downloaded databases. If one fails, the questions file
/// and the databases do not belong together, and no score from them can be trusted.
/// The references also go through the query guard (with nothing denied), and so do the predictions
/// in any run files given: the guard must never refuse a query that only reads.
/// </summary>
public static class VerifyCommand
{
    public static int Run(string[] args)
    {
        var options = new Options(args);
        var dataset = Setup.Dataset(options);
        options.RejectUnknown();

        var failures = new List<string>();
        var clock = Stopwatch.StartNew();
        var guard = new QueryGuard([]);
        foreach (var group in dataset.Questions.GroupBy(q => q.DbId))
        {
            using var database = new ReadOnlyDatabase(dataset.DatabasePath(group.Key), guard);
            foreach (var question in group)
            {
                var result = database.Run(question.GoldSql, Scorer.OfficialBudget, maxRows: null);
                if (result.Outcome != QueryOutcome.Rows)
                {
                    failures.Add($"q{question.Id} ({question.DbId}), {result.Outcome}: {result.Error}");
                }
            }
        }
        Console.WriteLine($"{dataset.Questions.Count} reference queries on {dataset.DatabaseIds.Count} databases, {clock.Elapsed.TotalSeconds:0} s");

        var checkedPredictions = 0;
        foreach (var run in options.Positional.Select(RunFile.Read))
        {
            foreach (var answers in run.Answers.Where(a => a["sql"] is not null).GroupBy(a => (string)a["db_id"]!))
            {
                using var database = new ReadOnlyDatabase(dataset.DatabasePath(answers.Key), guard);
                foreach (var answer in answers)
                {
                    checkedPredictions++;
                    if (database.Refusal((string)answer["sql"]!) is { } refusal)
                    {
                        failures.Add($"{Path.GetFileName(run.Path)} q{answer["question_id"]}: refused, {refusal}");
                    }
                }
            }
        }
        if (checkedPredictions > 0)
        {
            Console.WriteLine($"{checkedPredictions} predicted queries put through the guard");
        }

        if (failures.Count == 0)
        {
            Console.WriteLine("all ran");
            return 0;
        }
        Console.WriteLine($"{failures.Count} failed:");
        failures.ForEach(f => Console.WriteLine($"  {f}"));
        return 1;
    }
}
