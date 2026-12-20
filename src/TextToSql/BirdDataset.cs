using System.Text.Json;

namespace TextToSql;

public sealed record BirdQuestion(int Id, string DbId, string Question, string? Evidence, string GoldSql, string Difficulty);

/// <summary>BIRD questions plus the SQLite files they run against.</summary>
public sealed class BirdDataset
{
    private readonly Dictionary<int, BirdQuestion> byId;
    private readonly Dictionary<string, string> databases;

    private BirdDataset(List<BirdQuestion> questions, Dictionary<string, string> databases)
    {
        Questions = questions;
        byId = questions.ToDictionary(q => q.Id);
        this.databases = databases;
    }

    public IReadOnlyList<BirdQuestion> Questions { get; }

    public IReadOnlyCollection<string> DatabaseIds => databases.Keys;

    public static BirdDataset Load(string questionsFile, string databasesRoot)
    {
        if (!File.Exists(questionsFile))
        {
            throw new FileNotFoundException($"Questions file not found: {questionsFile}");
        }
        if (!Directory.Exists(databasesRoot))
        {
            throw new DirectoryNotFoundException($"Database folder not found: {databasesRoot}");
        }

        var questions = ReadQuestions(File.ReadAllText(questionsFile));
        var databases = FindDatabases(databasesRoot);
        var missing = questions.Select(q => q.DbId).Distinct().Where(id => !databases.ContainsKey(id)).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidDataException($"No .sqlite file under {databasesRoot} for: {string.Join(", ", missing)}");
        }
        return new BirdDataset(questions, databases);
    }

    public string DatabasePath(string dbId) =>
        databases.TryGetValue(dbId, out var path) ? path : throw new KeyNotFoundException($"Unknown database {dbId}.");

    /// <summary>The questions named in a set file, in the file's order.</summary>
    public IReadOnlyList<BirdQuestion> Select(IEnumerable<int> ids) =>
        ids.Select(id => byId.TryGetValue(id, out var q) ? q : throw new KeyNotFoundException($"Question {id} is not in the dataset.")).ToList();

    /// <summary>Accepts a JSON array (BIRD's dev.json) or JSON Lines (the Hugging Face export).</summary>
    public static List<BirdQuestion> ReadQuestions(string text)
    {
        var trimmed = text.TrimStart();
        var elements = new List<JsonElement>();
        if (trimmed.StartsWith('['))
        {
            using var doc = JsonDocument.Parse(trimmed);
            elements.AddRange(doc.RootElement.EnumerateArray().Select(e => e.Clone()));
        }
        else
        {
            foreach (var line in text.Split('\n'))
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    using var doc = JsonDocument.Parse(line);
                    elements.Add(doc.RootElement.Clone());
                }
            }
        }

        return elements.Select(e => new BirdQuestion(
            e.GetProperty("question_id").GetInt32(),
            e.GetProperty("db_id").GetString()!,
            e.GetProperty("question").GetString()!,
            e.TryGetProperty("evidence", out var evidence) && evidence.ValueKind == JsonValueKind.String ? evidence.GetString() : null,
            e.GetProperty("SQL").GetString()!,
            e.GetProperty("difficulty").GetString()!)).ToList();
    }

    /// <summary>Every database file under root by name, so a name is only ever matched whole.</summary>
    public static Dictionary<string, string> FindDatabases(string root)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(root, "*.sqlite", SearchOption.AllDirectories))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            // Archives made on a Mac carry "._name.sqlite" metadata files next to the real ones.
            if (name.StartsWith("._", StringComparison.Ordinal) || path.Contains("__MACOSX", StringComparison.Ordinal))
            {
                continue;
            }
            if (found.TryGetValue(name, out var other))
            {
                throw new InvalidDataException($"Two databases named {name}: {other} and {path}");
            }
            found[name] = path;
        }
        return found;
    }
}
