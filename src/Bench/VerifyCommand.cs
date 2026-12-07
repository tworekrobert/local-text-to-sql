using System.Diagnostics;
using TextToSql;

namespace Bench;

/// <summary>
/// Runs every reference query against the downloaded databases. If one fails, the questions file
/// and the databases do not belong together, and no score from them can be trusted.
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
        foreach (var group in dataset.Questions.GroupBy(q => q.DbId))
        {
            using var database = new ReadOnlyDatabase(dataset.DatabasePath(group.Key));
            foreach (var question in group)
            {
                var result = database.Run(question.GoldSql, Scorer.OfficialBudget, maxRows: null);
                if (result.Outcome != QueryOutcome.Rows)
                {
                    failures.Add($"q{question.Id} ({question.DbId}): {result.Error}");
                }
            }
        }

        Console.WriteLine($"{dataset.Questions.Count} reference queries on {dataset.DatabaseIds.Count} databases, {clock.Elapsed.TotalSeconds:0} s");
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
