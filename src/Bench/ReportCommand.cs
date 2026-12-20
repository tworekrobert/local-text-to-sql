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
/// R0 to R3 answer at temperature 0 and R4 samples, so the two kinds of rung get their own noise:
/// a step between temperature-0 rungs is measured against a temperature-0 repeat, and R4 counts as
/// clear only when it beats the rung below it with every seed that was run.
/// </summary>
public static class ReportCommand
{
    private static readonly string[] Difficulties = ["simple", "moderate", "challenging"];
    // The seed is left out on purpose: two R4 runs that differ only in seed are a repeat, and what they
    // change is the noise that sampling adds.
    private static readonly string[] SetupFields = ["set", "questions_file", "rung", "hints", "model", "digest", "ollama", "prompt_hash", "context", "reply_limit", "thinking", "candidates", "sample_temperature"];

    private sealed record Loaded(string Path, JsonObject Header, IReadOnlyList<JsonObject> Answers)
    {
        public string Set => (string)Header["set"]!;
        // Thinking on and off are different setups of one model; each gets its own section.
        public string Model => (string)Header["model"]! + ((string?)Header["thinking"] is "on" or "off" ? $" (thinking {(string)Header["thinking"]!})" : "");
        public bool Hints => (bool)Header["hints"]!;
        public string Rung => (string)Header["rung"]!;
        public string Setup => string.Join("|", SetupFields.Select(f => Header[f]?.ToJsonString()));
        // Only sampling runs record how many candidates they drew.
        public bool Samples => Header["candidates"] is not null;
        public long Seed => (long?)Header["seed"] ?? 1;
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
            var steady = Noise(setModel.Where(r => !r.Samples).ToList());
            var sampling = Noise(setModel.Where(r => r.Samples).ToList());
            foreach (var group in setModel.GroupBy(r => r.Hints).OrderByDescending(g => g.Key))
            {
                json.Add(Section(markdown, group.ToList(), steady, sampling));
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

    private static JsonObject Section(StringBuilder md, List<Loaded> group,
        (int Flips, int Shared, Loaded First, Loaded Second)? steady, (int Flips, int Shared, Loaded First, Loaded Second)? sampling)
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
            var seedLines = new List<string>();
            for (var i = 1; i < rungs.Count; i++)
            {
                var upper = rungs[i];
                var seeds = upper.Samples ? group.Where(r => r.Setup == upper.Setup).ToList() : [upper];
                var changes = seeds.Select(s => RunStats.Compare(rungs[i - 1].Answers, s.Answers)).ToList();
                var change = changes[0];
                // IsClear works both ways, so every seed also has to move the same way as the first.
                var clear = changes.All(c => RunStats.IsClear(c, steady?.Flips) && Math.Sign(c.Net) == Math.Sign(change.Net));
                var effect = !clear ? "within noise" : change.Net > 0 ? "clear" : "clearly worse";
                md.AppendLine(Invariant($"| {rungs[i - 1].Rung} → {upper.Rung} | {change.Fixed} | {change.Broken} | {change.Net:+0;-0;0} | {Chance(change.ByChance)} | {effect} |"));
                if (seeds.Count > 1)
                {
                    seedLines.Add($"{rungs[i - 1].Rung} → {upper.Rung} with each seed: "
                        + string.Join(", ", seeds.Zip(changes, (s, c) => Invariant($"{c.Net:+0;-0;0} (seed {s.Seed}, chance {Chance(c.ByChance)})"))) + ".");
                }
                stepJson.Add(new JsonObject
                {
                    ["from"] = rungs[i - 1].Rung,
                    ["to"] = upper.Rung,
                    ["shared"] = change.Shared,
                    ["fixed"] = change.Fixed,
                    ["broken"] = change.Broken,
                    ["by_chance"] = Math.Round(change.ByChance, 4),
                    ["net_per_seed"] = new JsonArray(changes.Select(c => (JsonNode?)c.Net).ToArray()),
                    ["clear"] = clear,
                });
            }
            md.AppendLine();
            seedLines.ForEach(l => md.AppendLine(l).AppendLine());
        }

        md.AppendLine(steady is { } t
            ? $"Noise at temperature 0: running {Describe(t)}. A step counts as clear only when its net change is bigger than {t.Flips}."
            : "Noise at temperature 0: not measured on this set, so those steps are judged on chance alone.").AppendLine();
        if (sampling is { } m)
        {
            md.AppendLine($"Noise from sampling: running {Describe(m)}. A sampling rung counts as clear only when it beats the rung below it with every seed.").AppendLine();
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
            ["noise_flips_temperature_0"] = steady?.Flips,
            ["noise_flips_sampling"] = sampling?.Flips,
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

    private static string Describe((int Flips, int Shared, Loaded First, Loaded Second) noise) =>
        $"{noise.First.Rung} with hints {(noise.First.Hints ? "on" : "off")} twice, with an identical setup{(noise.First.Samples ? $" apart from the seed ({noise.First.Seed} and {noise.Second.Seed})" : "")}, "
        + $"changed {noise.Flips} of {noise.Shared} answers ({RunStats.Score(noise.First.Answers.ToList()).Correct} and {RunStats.Score(noise.Second.Answers.ToList()).Correct} correct)";

    private static string Chance(double p) => p < 0.001 ? "under 0.1 %" : Invariant($"{100 * p:0.#} %");

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
