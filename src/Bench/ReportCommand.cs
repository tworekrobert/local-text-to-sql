using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TextToSql;

namespace Bench;

/// <summary>
/// Turns run files into the results report. Runs are grouped by question set, model and hint
/// setting; within a group each rung is compared with the one below it on the same questions.
/// A second run with an identical setup is a repeat, and the answers it changes are the noise floor.
/// </summary>
public static class ReportCommand
{
    private static readonly string[] Difficulties = ["simple", "moderate", "challenging"];
    // The seed is left out on purpose: two R4 runs that differ only in seed are a repeat, and what they
    // change is the noise that sampling adds.
    private static readonly string[] SetupFields = ["set", "rung", "hints", "model", "digest", "ollama", "prompt_hash", "context", "reply_limit", "thinking", "candidates", "sample_temperature"];

    private sealed record Loaded(string Path, JsonObject Header, IReadOnlyList<JsonObject> Answers)
    {
        public string Set => (string)Header["set"]!;
        // Thinking on and off are different setups of one model; each gets its own section.
        public string Model => (string)Header["model"]! + ((string?)Header["thinking"] is "on" or "off" ? $" (thinking {(string)Header["thinking"]!})" : "");
        public bool Hints => (bool)Header["hints"]!;
        public string Rung => (string)Header["rung"]!;
        public string Setup => string.Join("|", SetupFields.Select(f => Header[f]?.ToJsonString()));
    }

    public static int Run(string[] args)
    {
        var options = new Options(args);
        var output = options.Get("out", Path.Combine("runs", "report"));
        options.RejectUnknown();

        var paths = options.Positional.Count > 0
            ? options.Positional
            : Directory.EnumerateFiles("runs", "*.jsonl", SearchOption.AllDirectories).Order().ToList();
        var runs = paths.Select(p => RunFile.Read(p)).Where(r => r.Answers.Count > 0)
            .Select(r => new Loaded(r.Path.Replace('\\', '/'), r.Header, r.Answers))
            .OrderBy(r => (string?)r.Header["started"], StringComparer.Ordinal)
            .ToList();
        if (runs.Count == 0)
        {
            throw new UsageException("No run files with answers found.");
        }

        var markdown = new StringBuilder();
        var json = new JsonArray();
        markdown.AppendLine("# Results").AppendLine();
        markdown.AppendLine($"Built from {runs.Count} run files. An answer counts as correct when its query returns the same rows as BIRD's");
        markdown.AppendLine("reference query, scored the way BIRD's evaluation.py scores it. Range: where the true score lies with");
        markdown.AppendLine("95 % confidence, given how many questions were asked.").AppendLine();

        foreach (var setModel in runs.GroupBy(r => (r.Set, r.Model)))
        {
            var noise = Noise(setModel.ToList());
            foreach (var group in setModel.GroupBy(r => r.Hints).OrderByDescending(g => g.Key))
            {
                json.Add(Section(markdown, group.ToList(), noise));
            }
            HintsSection(markdown, setModel.ToList());
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output + ".md", markdown.ToString());
        File.WriteAllText(output + ".json", json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Console.Write(markdown);
        Console.WriteLine($"Written to {output}.md and {output}.json");
        return 0;
    }

    /// <summary>Most answers a repeat of an identical setup changed, or null when nothing was repeated.</summary>
    private static (int Flips, int Shared, Loaded First, Loaded Second)? Noise(List<Loaded> runs)
    {
        (int, int, Loaded, Loaded)? widest = null;
        foreach (var same in runs.GroupBy(r => r.Setup).Where(g => g.Count() > 1))
        {
            var first = same.First();
            foreach (var repeat in same.Skip(1))
            {
                var change = RunStats.Compare(first.Answers, repeat.Answers);
                var flips = change.Fixed + change.Broken;
                if (widest is null || flips > widest.Value.Item1)
                {
                    widest = (flips, change.Shared, first, repeat);
                }
            }
        }
        return widest;
    }

    private static JsonObject Section(StringBuilder md, List<Loaded> group, (int Flips, int Shared, Loaded First, Loaded Second)? noise)
    {
        var first = group[0];
        // One run per rung: the earliest. Later runs with the same setup are repeats, used only for noise.
        var rungs = group.GroupBy(r => r.Rung).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.First()).ToList();

        md.AppendLine($"## {first.Set} · {first.Model} · hints {(first.Hints ? "on" : "off")}").AppendLine();
        md.AppendLine("| Rung | Correct | Score | Range | Simple | Moderate | Challenging | Query failed | No SQL | s / question | Model calls |");
        md.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
        var rungJson = new JsonArray();
        foreach (var run in rungs)
        {
            var score = RunStats.Score(run.Answers.ToList());
            var byDifficulty = Difficulties.ToDictionary(d => d, d => RunStats.Score(run.Answers.Where(a => (string?)a["difficulty"] == d).ToList()));
            var failed = run.Answers.Count(a => (string?)a["verdict"] is "prediction_failed");
            var noSql = run.Answers.Count(a => (string?)a["verdict"] is "no_sql");
            var seconds = run.Answers.Average(a => (double)a["seconds"]!);
            var calls = run.Answers.Average(a => (int)a["model_calls"]!);
            md.AppendLine(Invariant($"| {run.Rung} | {score.Correct} / {score.Total} | {score.Percent:0.0} % | {score.Low:0.0} – {score.High:0.0} % | ")
                + string.Join(" | ", byDifficulty.Values.Select(s => $"{s.Correct} / {s.Total}"))
                + Invariant($" | {failed} | {noSql} | {seconds:0.0} | {calls:0.0} |"));

            rungJson.Add(new JsonObject
            {
                ["rung"] = run.Rung,
                ["file"] = run.Path,
                ["correct"] = score.Correct,
                ["total"] = score.Total,
                ["percent"] = Math.Round(score.Percent, 2),
                ["low"] = Math.Round(score.Low, 2),
                ["high"] = Math.Round(score.High, 2),
                ["by_difficulty"] = new JsonObject(byDifficulty.Select(kv =>
                    KeyValuePair.Create(kv.Key, (JsonNode?)new JsonObject { ["correct"] = kv.Value.Correct, ["total"] = kv.Value.Total }))),
                ["query_failed"] = failed,
                ["no_sql"] = noSql,
                ["seconds_per_question"] = Math.Round(seconds, 2),
                ["model_calls_per_question"] = Math.Round(calls, 2),
            });
        }
        md.AppendLine();

        var stepJson = new JsonArray();
        if (rungs.Count > 1)
        {
            md.AppendLine("Each rung against the one before it, on the questions both answered:").AppendLine();
            md.AppendLine("| Step | Fixed | Broken | Net | Chance of a split this lopsided | Effect |");
            md.AppendLine("|---|---|---|---|---|---|");
            for (var i = 1; i < rungs.Count; i++)
            {
                var change = RunStats.Compare(rungs[i - 1].Answers, rungs[i].Answers);
                var clear = RunStats.IsClear(change, noise?.Flips);
                md.AppendLine(Invariant($"| {rungs[i - 1].Rung} → {rungs[i].Rung} | {change.Fixed} | {change.Broken} | {change.Net:+0;-0;0} | {Chance(change.ByChance)} | {(clear ? "clear" : "within noise")} |"));
                stepJson.Add(new JsonObject
                {
                    ["from"] = rungs[i - 1].Rung,
                    ["to"] = rungs[i].Rung,
                    ["shared"] = change.Shared,
                    ["fixed"] = change.Fixed,
                    ["broken"] = change.Broken,
                    ["by_chance"] = Math.Round(change.ByChance, 4),
                    ["clear"] = clear,
                });
            }
            md.AppendLine();
        }

        if (noise is { } n)
        {
            md.AppendLine($"Noise: running {n.First.Rung} with hints {(n.First.Hints ? "on" : "off")} twice, with an identical setup, changed {n.Flips} of {n.Shared} answers "
                + $"({RunStats.Score(n.First.Answers.ToList()).Correct} and {RunStats.Score(n.Second.Answers.ToList()).Correct} correct). "
                + $"A step counts as clear only when its net change is bigger than {n.Flips}.").AppendLine();
        }
        else
        {
            md.AppendLine("Noise: not measured yet for this model and set, so effects are judged on chance alone.").AppendLine();
        }

        md.AppendLine("Run files: " + string.Join(", ", group.Select(r => $"`{r.Path}`"))).AppendLine();

        return new JsonObject
        {
            ["set"] = first.Set,
            ["model"] = first.Model,
            ["digest"] = (string?)first.Header["digest"],
            ["hints"] = first.Hints,
            ["rungs"] = rungJson,
            ["steps"] = stepJson,
            ["noise_flips"] = noise?.Flips,
        };
    }

    private static void HintsSection(StringBuilder md, List<Loaded> runs)
    {
        var pairs = runs.GroupBy(r => r.Rung)
            .Select(g => (Rung: g.Key, On: g.FirstOrDefault(r => r.Hints), Off: g.FirstOrDefault(r => !r.Hints)))
            .Where(p => p.On is not null && p.Off is not null)
            .OrderBy(p => p.Rung, StringComparer.Ordinal)
            .ToList();
        if (pairs.Count == 0)
        {
            return;
        }
        md.AppendLine($"### {runs[0].Set} · {runs[0].Model} · what BIRD's hints are worth").AppendLine();
        md.AppendLine("| Rung | With hints | Without | Lost without hints |");
        md.AppendLine("|---|---|---|---|");
        foreach (var (rung, on, off) in pairs)
        {
            var change = RunStats.Compare(on!.Answers, off!.Answers);
            md.AppendLine(Invariant($"| {rung} | {RunStats.Score(on.Answers.ToList()).Percent:0.0} % | {RunStats.Score(off.Answers.ToList()).Percent:0.0} % | {-change.Net} questions |"));
        }
        md.AppendLine();
    }

    private static string Chance(double p) => p < 0.001 ? "under 0.1 %" : Invariant($"{100 * p:0.#} %");

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
