namespace Bench;

/// <summary>"--name value" pairs, bare "--flag" switches and positional words, in any order.</summary>
public sealed class Options
{
    private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);
    private readonly HashSet<string> flags = new(StringComparer.Ordinal);
    private readonly HashSet<string> read = new(StringComparer.Ordinal);

    public Options(IEnumerable<string> args, params string[] flagNames)
    {
        var queue = new Queue<string>(args);
        while (queue.Count > 0)
        {
            var arg = queue.Dequeue();
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                Positional.Add(arg);
            }
            else if (flagNames.Contains(arg[2..]))
            {
                flags.Add(arg[2..]);
            }
            else if (queue.Count == 0 || queue.Peek().StartsWith("--", StringComparison.Ordinal))
            {
                throw new UsageException($"{arg} needs a value.");
            }
            else if (!values.TryAdd(arg[2..], queue.Dequeue()))
            {
                // Two --deny lists would leave the first one's columns readable.
                throw new UsageException($"{arg} is given twice, and the second would replace the first. Give it once.");
            }
        }
    }

    public List<string> Positional { get; } = [];

    public bool Flag(string name) => flags.Contains(name);

    public string? Get(string name)
    {
        read.Add(name);
        return values.GetValueOrDefault(name);
    }

    public string Get(string name, string fallback) => Get(name) ?? fallback;

    public string Required(string name) => Get(name) ?? throw new UsageException($"--{name} is required.");

    public int Int(string name, int fallback)
    {
        var text = Get(name);
        if (text is null)
        {
            return fallback;
        }
        return int.TryParse(text, out var value) && value > 0
            ? value
            : throw new UsageException($"--{name} must be a positive whole number, got {text}.");
    }

    /// <summary>Call after reading everything, so a typo like --modle fails instead of being ignored.</summary>
    public void RejectUnknown()
    {
        var unknown = values.Keys.Where(k => !read.Contains(k)).ToList();
        if (unknown.Count > 0)
        {
            throw new UsageException($"Unknown option: --{unknown[0]}");
        }
    }
}

public sealed class UsageException(string message) : Exception(message);
