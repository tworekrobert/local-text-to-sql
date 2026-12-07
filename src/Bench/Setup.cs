using TextToSql;

namespace Bench;

/// <summary>The options every model-using command shares.</summary>
public static class Setup
{
    public static BirdDataset Dataset(Options options) =>
        BirdDataset.Load(options.Get("questions", "data/dev_20251106.json"), options.Get("databases", "data"));

    public static LocalModel Model(Options options)
    {
        var url = options.Get("ollama", "http://localhost:11434");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint))
        {
            throw new UsageException($"--ollama is not a URL: {url}");
        }
        bool? thinking = options.Get("thinking") switch
        {
            null => null,
            "on" => true,
            "off" => false,
            var other => throw new UsageException($"--thinking takes on or off, got {other}."),
        };
        return new LocalModel(endpoint, options.Required("model"), options.Int("context", 8192), options.Int("reply-limit", 1024), thinking);
    }

    /// <summary>--deny takes "table.column" names separated by commas.</summary>
    public static QueryGuard Guard(Options options)
    {
        try
        {
            return new QueryGuard((options.Get("deny") ?? "").Split(','));
        }
        catch (ArgumentException ex)
        {
            throw new UsageException(ex.Message);
        }
    }

    public static Rung Rung(string name) =>
        Enum.TryParse<Rung>(name, ignoreCase: true, out var rung) && Enum.IsDefined(rung)
            ? rung
            : throw new UsageException($"Unknown rung {name}. Built: {string.Join(", ", Enum.GetNames<Rung>())}.");

    public static IReadOnlyList<int> ReadSet(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Set file not found: {path}");
        }
        var ids = new List<int>();
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }
            ids.Add(int.TryParse(line, out var id) ? id : throw new InvalidDataException($"{path}: not a question id: {line}"));
        }
        if (ids.Count != ids.Distinct().Count())
        {
            throw new InvalidDataException($"{path} lists a question twice.");
        }
        return ids;
    }
}
