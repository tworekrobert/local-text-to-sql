using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TextToSql;

/// <summary>
/// One run as JSON Lines: a header describing the exact setup, then one line per answered question.
/// Every line is flushed to disk as it is written, so a crash loses at most the question in progress,
/// and running the same command again continues where it stopped.
/// </summary>
public sealed class RunFile
{
    // Fields that must match for a resumed run to stay one experiment.
    private static readonly string[] SetupFields =
        ["set", "questions_file", "rung", "hints", "model", "digest", "ollama", "prompt", "prompt_hash", "context", "reply_limit", "thinking",
         "candidates", "sample_temperature", "seed"];

    private readonly List<JsonObject> answers;
    private readonly HashSet<int> answered;

    private RunFile(string path, JsonObject header, List<JsonObject> answers)
    {
        Path = path;
        Header = header;
        this.answers = answers;
        answered = answers.Select(a => (int)a["question_id"]!).ToHashSet();
    }

    public string Path { get; }

    public JsonObject Header { get; }

    public IReadOnlyList<JsonObject> Answers => answers;

    public bool IsAnswered(int questionId) => answered.Contains(questionId);

    /// <summary>Creates the file, or reopens it if the setup matches the one it was started with.</summary>
    public static RunFile OpenOrCreate(string path, JsonObject header)
    {
        if (!File.Exists(path))
        {
            var directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            var created = new RunFile(path, header, []);
            created.AppendLine(new JsonObject { ["type"] = "header", ["run"] = header.DeepClone() });
            return created;
        }

        var existing = Read(path);
        var changed = SetupFields
            .Where(f => !JsonNode.DeepEquals(existing.Header[f], header[f]))
            .Select(f => $"{f}: {existing.Header[f]?.ToJsonString() ?? "none"} -> {header[f]?.ToJsonString() ?? "none"}")
            .ToList();
        if (changed.Count > 0)
        {
            throw new InvalidOperationException(
                $"{path} was started with a different setup ({string.Join("; ", changed)}). Use another --out file.");
        }
        return existing;
    }

    public static RunFile Read(string path)
    {
        JsonObject? header = null;
        var answers = new List<JsonObject>();
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            JsonObject entry;
            try
            {
                entry = JsonNode.Parse(line)!.AsObject();
            }
            catch (JsonException)
            {
                // A line cut short by a crash. That question was never finished, so it simply runs again.
                continue;
            }
            switch ((string?)entry["type"])
            {
                case "header":
                    header ??= entry["run"]!.AsObject();
                    break;
                case "answer":
                    answers.Add(entry);
                    break;
            }
        }
        return new RunFile(path, header ?? throw new InvalidDataException($"{path} has no header line."), answers);
    }

    public void Append(JsonObject answer)
    {
        var id = (int)answer["question_id"]!;
        if (!answered.Add(id))
        {
            throw new InvalidOperationException($"Question {id} is already in {Path}.");
        }
        var line = new JsonObject { ["type"] = "answer" };
        foreach (var (key, value) in answer)
        {
            line[key] = value?.DeepClone();
        }
        AppendLine(line);
        answers.Add(line);
    }

    private void AppendLine(JsonObject entry)
    {
        using var stream = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.Read);
        // If the last write was cut off mid-line, start on a fresh line so the new entry stays readable.
        if (stream.Length > 0 && LastByte(Path) != (byte)'\n')
        {
            stream.WriteByte((byte)'\n');
        }
        var bytes = Encoding.UTF8.GetBytes(entry.ToJsonString() + "\n");
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    private static int LastByte(string path)
    {
        using var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        reader.Seek(-1, SeekOrigin.End);
        return reader.ReadByte();
    }
}
