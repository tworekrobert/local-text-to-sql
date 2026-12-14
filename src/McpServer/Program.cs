using McpServer;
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

// Opened before the server starts, so a wrong --db path stops it with a clear message right away.
Workspace workspace;
try
{
    workspace = Workspace.Open(builder.Configuration);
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
