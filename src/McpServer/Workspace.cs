using Microsoft.Extensions.Configuration;
using TextToSql;

namespace McpServer;

/// <summary>
/// The one database this server answers about, opened read-only with the guard on, and the agent
/// that writes SQL for it. A SQLite connection serves one query at a time, so tool calls take turns.
/// </summary>
public sealed class Workspace : IDisposable
{
    /// <summary>The options Open reads; anything else on the command line stops the server.</summary>
    public static readonly IReadOnlySet<string> Options = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "db", "deny", "model", "rung", "ollama", "context", "reply-limit", "thinking",
    };

    private readonly SemaphoreSlim turn = new(1, 1);

    private Workspace(string name, ReadOnlyDatabase database, SqlAgent? agent)
    {
        Name = name;
        Database = database;
        Agent = agent;
    }

    public string Name { get; }

    public ReadOnlyDatabase Database { get; }

    /// <summary>Null when the server was started without --model: then only hand-written queries run.</summary>
    public SqlAgent? Agent { get; }

    public static Workspace Open(IConfiguration settings)
    {
        var path = settings["db"] ?? throw new InvalidOperationException("Start the server with --db <path to a .sqlite file>.");
        var guard = new QueryGuard((settings["deny"] ?? "").Split(','));
        var database = new ReadOnlyDatabase(path, guard);

        SqlAgent? agent = null;
        if (settings["model"] is { } tag)
        {
            var url = settings["ollama"] ?? "http://localhost:11434";
            if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint))
            {
                throw new ArgumentException($"--ollama is not a URL: {url}");
            }
            var name = settings["rung"] ?? "R3";
            if (!Enum.TryParse<Rung>(name, ignoreCase: true, out var rung) || !Enum.IsDefined(rung))
            {
                throw new ArgumentException($"Unknown rung {name}. Built: {string.Join(", ", Enum.GetNames<Rung>())}.");
            }
            // A thinking model such as qwen3:14b needs more room than the defaults, as in the bench.
            bool? thinking = settings["thinking"] switch
            {
                null => null,
                "on" => true,
                "off" => false,
                var other => throw new ArgumentException($"--thinking takes on or off, got {other}."),
            };
            var model = new LocalModel(endpoint, tag, Number(settings, "context", 8192), Number(settings, "reply-limit", 1024), thinking);
            agent = new SqlAgent(model, rung);
        }
        return new Workspace(Path.GetFileNameWithoutExtension(path), database, agent);
    }

    private static int Number(IConfiguration settings, string name, int fallback) => settings[name] switch
    {
        null => fallback,
        var text when int.TryParse(text, out var value) && value > 0 => value,
        var text => throw new ArgumentException($"--{name} must be a positive whole number, got {text}."),
    };

    public async Task<T> TakeTurnAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        await turn.WaitAsync(ct);
        try
        {
            return await work();
        }
        finally
        {
            turn.Release();
        }
    }

    public void Dispose()
    {
        Database.Dispose();
        turn.Dispose();
    }
}
