using System.Globalization;
using System.Text.Json.Nodes;
using TextToSql;

namespace Bench;

/// <summary>The headline numbers of one run file. The full report with comparisons comes later.</summary>
public static class SummaryCommand
{
    private static readonly string[] Difficulties = ["simple", "moderate", "challenging"];

    public static int Run(string[] args)
    {
        var options = new Options(args);
        options.RejectUnknown();
        var path = options.Positional.Count == 1 ? options.Positional[0] : throw new UsageException("summary takes one run file.");
        Print(RunFile.Read(path));
        return 0;
    }

    public static void Print(RunFile run)
    {
        var h = run.Header;
        var answers = run.Answers;
        Console.WriteLine($"{h["set"]}  {h["rung"]}  {h["model"]}  hints {((bool)h["hints"]! ? "on" : "off")}  prompt {h["prompt"]}");
        Console.WriteLine($"answered {answers.Count} of {h["set_size"]}");
        if (answers.Count == 0)
        {
            return;
        }

        var correct = answers.Count(a => Verdict(a) == "correct");
        Console.WriteLine($"execution accuracy  {correct} / {answers.Count} = {Percent(correct, answers.Count)}");

        var parts = Difficulties
            .Select(d => (d, all: answers.Where(a => (string?)a["difficulty"] == d).ToList()))
            .Where(x => x.all.Count > 0)
            .Select(x => $"{x.d} {x.all.Count(a => Verdict(a) == "correct")}/{x.all.Count}");
        Console.WriteLine($"  {string.Join("   ", parts)}");

        Console.WriteLine($"no SQL in reply {Count(answers, "no_sql")} · query failed {Count(answers, "prediction_failed")} · reference failed {Count(answers, "reference_failed")}");

        var seconds = answers.Select(a => (double)a["seconds"]!).Order().ToList();
        Console.WriteLine(Invariant($"seconds per question  average {seconds.Average():0.0} · median {seconds[seconds.Count / 2]:0.0} · slowest {seconds[^1]:0.0}"));

        var promptTokens = answers.Select(a => (long?)a["prompt_tokens"]).OfType<long>().ToList();
        var full = answers.Count(a => (bool?)a["context_full"] == true);
        if (promptTokens.Count > 0)
        {
            Console.WriteLine(Invariant($"prompt tokens  largest {promptTokens.Max():N0} of {(int)h["context"]!:N0} context · {full} prompts filled it"));
        }

        var shares = answers.Select(a => (double?)a["gpu_share"]).OfType<double>().ToList();
        if (shares.Count > 0)
        {
            var below = shares.Count(s => s < 0.999);
            Console.WriteLine(below == 0
                ? "model fully on the GPU for every answer"
                : Invariant($"model partly off the GPU for {below} answers (lowest {shares.Min():P0} on the GPU)"));
        }
    }

    private static string Verdict(JsonObject answer) => (string)answer["verdict"]!;

    private static int Count(IEnumerable<JsonObject> answers, string verdict) => answers.Count(a => Verdict(a) == verdict);

    private static string Percent(int part, int whole) => (100.0 * part / whole).ToString("0.0", CultureInfo.InvariantCulture) + " %";

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
