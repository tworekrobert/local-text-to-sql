using McpServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// text-to-sql-mcp --db <file.sqlite> [--model <tag>] [--deny table.column,...] [--rung R3] [--ollama <url>]
//                 [--context 8192] [--reply-limit 1024] [--thinking on|off]
var builder = Host.CreateApplicationBuilder(args);

// Standard output carries the protocol, so every log line goes to standard error, and only
// warnings and errors: the SDK logs each call at Information, which buries anything useful.
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Warning);

// The configuration reader drops a word without dashes, and an option with no value after it, in
// silence: --deny left at the end with its value forgotten would start a server that hides nothing.
// A repeated option keeps only its last value, so a second --deny would undo the first.
var given = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
for (var i = 0; i < args.Length; i++)
{
    if (!args[i].StartsWith("--", StringComparison.Ordinal))
    {
        Console.Error.WriteLine($"Unexpected argument: {args[i]}");
        return 1;
    }
    if (!given.Add(args[i][2..].Split('=')[0]))
    {
        Console.Error.WriteLine($"{args[i].Split('=')[0]} is given twice, and the second would replace the first. Give it once.");
        return 1;
    }
    if (!args[i].Contains('=') && ++i == args.Length)
    {
        Console.Error.WriteLine($"{args[i - 1]} needs a value.");
        return 1;
    }
}

// Settings come from the command line only. The host's own configuration also reads environment
// variables and appsettings.json, so a stray DENY or MODEL variable could change what the server hides.
var settings = new ConfigurationBuilder().AddCommandLine(args).Build();

// A misspelt option would be dropped in silence: --denied instead of --deny leaves every column readable.
if (settings.GetChildren().Select(child => child.Key).FirstOrDefault(key => !Workspace.Options.Contains(key)) is { } unknown)
{
    Console.Error.WriteLine($"Unknown option: --{unknown}");
    return 1;
}

// Opened before the server starts, so a wrong --db path stops it with a clear message right away.
Workspace workspace;
try
{
    workspace = Workspace.Open(settings);
}
catch (Exception ex) when (ex is InvalidOperationException or FileNotFoundException or ArgumentException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

using (workspace)
{
    builder.Services.AddSingleton(workspace);
    builder.Services.AddMcpServer()
        .WithStdioServerTransport()
        .WithTools<DatabaseTools>();
    await builder.Build().RunAsync();
}
return 0;
