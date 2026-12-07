namespace Bench;

/// <summary>
/// Draws a fixed random sample of question ids into a set file. The same seed always gives the same
/// order, and a smaller count is the start of a larger one, so dev-50 is the first 50 of dev-300.
/// </summary>
public static class SampleCommand
{
    public static int Run(string[] args)
    {
        var options = new Options(args);
        var count = options.Int("count", 0);
        var seed = options.Int("seed", 0);
        var output = options.Required("out");
        var questionsFile = options.Get("questions", "data/dev_20251106.json");
        options.RejectUnknown();
        if (count == 0 || seed == 0)
        {
            throw new UsageException("sample needs --count and --seed.");
        }

        var ids = TextToSql.BirdDataset.ReadQuestions(File.ReadAllText(questionsFile)).Select(q => q.Id).Order().ToArray();
        if (count > ids.Length)
        {
            throw new UsageException($"Only {ids.Length} questions in {questionsFile}.");
        }

        new Random(seed).Shuffle(ids);
        var lines = new[] { $"# {count} of {ids.Length} questions from {Path.GetFileName(questionsFile)}, seed {seed}" }
            .Concat(ids.Take(count).Select(id => id.ToString()));
        File.WriteAllLines(output, lines);
        Console.WriteLine($"Wrote {count} ids to {output}");
        return 0;
    }
}
