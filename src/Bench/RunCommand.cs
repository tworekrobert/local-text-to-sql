using System.Diagnostics;
using System.Text.Json.Nodes;
using TextToSql;

namespace Bench;

/// <summary>Answers every question of a set with one rung and scores each answer as it goes.</summary>
public static class RunCommand
{
    public static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        var options = new Options(args, "no-hints");
        var setPath = options.Required("set");
        // Parsed right away so "r3" or "3" is filed and reported as R3, like every other R3 run.
        var ladder = Setup.Rung(options.Get("rung", "R0"));
        var hints = !options.Flag("no-hints");
        var model = Setup.Model(options);
        var dataset = Setup.Dataset(options);
        var output = options.Get("out");
        var backup = options.Get("backup");
        var seed = options.Int("seed", 1);
        options.RejectUnknown();

        var setName = Path.GetFileNameWithoutExtension(setPath);
        var questions = dataset.Select(Setup.ReadSet(setPath));
        var agent = new SqlAgent(model, ladder, seed);
        // Thinking on and off are different setups, like hints off or another seed, so each gets its own file.
        var thinking = model.Thinking switch { true => ".think-on", false => ".think-off", null => "" };
        output ??= Path.Combine("runs", $"{setName}.{ladder}.{model.Tag.Replace(':', '-').Replace('/', '-')}{thinking}{(hints ? "" : ".nohints")}{(ladder >= Rung.R4 && seed != 1 ? $".seed{seed}" : "")}.jsonl");

        var header = new JsonObject
        {
            ["set"] = setName,
            ["set_size"] = questions.Count,
            ["questions_file"] = Path.GetFileName(options.Get("questions", "data/dev_20251106.json")),
            ["rung"] = ladder.ToString(),
            ["hints"] = hints,
            ["model"] = model.Tag,
            ["digest"] = await model.DigestAsync(ct),
            ["ollama"] = await model.OllamaVersionAsync(ct),
            ["prompt"] = string.Join("+", agent.Prompts.Select(p => p.Name)),
            ["prompt_hash"] = PromptTemplate.CombinedHash(agent.Prompts),
            ["context"] = model.ContextLength,
            ["reply_limit"] = model.ReplyLimit,
            ["thinking"] = model.Thinking is { } t ? (t ? "on" : "off") : "model default",
            ["temperature"] = 0,
            ["machine"] = Environment.MachineName,
            ["started"] = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"),
        };
        if (ladder >= Rung.R4)
        {
            // Only R4 samples; its settings are part of the setup, the seed included.
            header["candidates"] = SqlAgent.CandidateCount;
            header["sample_temperature"] = SqlAgent.SampleTemperature;
            header["seed"] = seed;
        }
        var run = RunFile.OpenOrCreate(output, header);
        var todo = questions.Where(q => !run.IsAnswered(q.Id)).ToList();
        Console.WriteLine($"{output}: {run.Answers.Count} done, {todo.Count} to go");

        var databases = new Dictionary<string, ReadOnlyDatabase>(StringComparer.Ordinal);
        try
        {
            var number = run.Answers.Count;
            foreach (var question in todo)
            {
                ct.ThrowIfCancellationRequested();
                number++;
                if (!databases.TryGetValue(question.DbId, out var database))
                {
                    database = new ReadOnlyDatabase(dataset.DatabasePath(question.DbId));
                    databases[question.DbId] = database;
                }

                var clock = Stopwatch.StartNew();
                var attempt = await agent.WriteSqlAsync(question.DbId, database, question.Question, hints ? question.Evidence : null, ct);
                var score = attempt.Sql is null ? null : Scorer.Run(database, attempt.Sql, question.GoldSql);
                clock.Stop();
                var fit = await model.GpuFitAsync(ct);

                var verdict = score is null ? "no_sql" : Label(score.Verdict);
                run.Append(new JsonObject
                {
                    ["question_id"] = question.Id,
                    ["db_id"] = question.DbId,
                    ["difficulty"] = question.Difficulty,
                    ["verdict"] = verdict,
                    ["sql"] = attempt.Sql,
                    ["error"] = score?.Error,
                    ["rows"] = score?.PredictedRows,
                    ["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 2),
                    ["model_seconds"] = Math.Round(attempt.ModelTime.TotalSeconds, 2),
                    ["model_calls"] = attempt.ModelCalls,
                    ["tables"] = attempt.Tables is null ? null : new JsonArray(attempt.Tables.Select(t => (JsonNode)t).ToArray()),
                    ["repairs"] = attempt.Repairs,
                    ["candidates"] = attempt.Candidates,
                    ["votes"] = attempt.Votes,
                    ["prompt_tokens"] = attempt.PromptTokens,
                    ["reply_tokens"] = attempt.ReplyTokens,
                    // A prompt as long as the context window was probably cut short by Ollama.
                    ["context_full"] = attempt.PromptTokens >= model.ContextLength,
                    ["gpu_share"] = fit is null ? null : Math.Round(fit.GpuShare, 3),
                    ["loaded_context"] = fit?.ContextLength,
                    ["reply"] = attempt.Reply,
                });
                Console.WriteLine($"{number,5}/{questions.Count}  q{question.Id,-5} {verdict,-18} {clock.Elapsed.TotalSeconds,6:0.0} s");
            }
        }
        finally
        {
            foreach (var database in databases.Values)
            {
                database.Dispose();
            }
            if (backup is not null)
            {
                CopyToBackup(output, backup);
            }
        }

        Console.WriteLine();
        SummaryCommand.Print(RunFile.Read(output));
        return 0;
    }

    private static string Label(Verdict verdict) => verdict switch
    {
        Verdict.Correct => "correct",
        Verdict.Wrong => "wrong",
        Verdict.PredictionFailed => "prediction_failed",
        Verdict.ReferenceFailed => "reference_failed",
        _ => throw new ArgumentOutOfRangeException(nameof(verdict)),
    };

    private static void CopyToBackup(string runPath, string folder)
    {
        if (!Directory.Exists(folder))
        {
            Console.Error.WriteLine($"Backup folder {folder} is not there (drive unplugged?). Run file not copied.");
            return;
        }
        var target = Path.Combine(folder, Path.GetFileName(runPath));
        File.Copy(runPath, target, overwrite: true);
        Console.WriteLine($"Copied to {target}");
    }
}
