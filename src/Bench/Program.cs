using Bench;
using TextToSql;

const string usage = """
    Usage:
      bench ask <question> --db <db_id> --model <tag> [--hint <text>] [--rung R3] [--deny table.column,...]
      bench run --set <file> --model <tag> [--rung R0|R1|R2|R3|R4] [--seed 1] [--no-hints] [--out <file>] [--backup <folder>]
      bench sample --count <n> --seed <n> --out <file>
      bench summary <run file>
      bench report [run files] [--out runs/report]
      bench verify [run files]

    Shared options:
      --questions <file>     BIRD questions (default data/dev_20251106.json)
      --databases <folder>   searched for <db_id>.sqlite (default data)
      --ollama <url>         default http://localhost:11434
      --context <tokens>     context length the model is loaded with (default 8192)
      --reply-limit <tokens> most tokens per reply (default 1024)
      --thinking on|off      only for reasoning models; omitted, the model decides
    """;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    // Only run and ask watch the token. Anything else (verify takes minutes) has to be let go.
    if (args.FirstOrDefault() is not ("run" or "ask"))
    {
        return;
    }
    e.Cancel = true;
    stop.Cancel();
    Console.Error.WriteLine(args[0] == "run"
        ? "Stopping now. Run the same command again to continue from the last finished question."
        : "Stopping now.");
};

try
{
    return args.FirstOrDefault() switch
    {
        "ask" => await AskCommand.RunAsync(args[1..], stop.Token),
        "run" => await RunCommand.RunAsync(args[1..], stop.Token),
        "sample" => SampleCommand.Run(args[1..]),
        "summary" => SummaryCommand.Run(args[1..]),
        "verify" => VerifyCommand.Run(args[1..]),
        "report" => ReportCommand.Run(args[1..]),
        _ => throw new UsageException("Pick a command."),
    };
}
catch (UsageException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine();
    Console.Error.WriteLine(usage);
    return 2;
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    return 130;
}
catch (OperationCanceledException)
{
    // Not Ctrl+C: the HTTP client gave up waiting for the model.
    Console.Error.WriteLine($"A model call ran past {LocalModel.CallLimit.TotalMinutes:0} minutes and was stopped. Run the same command again to continue.");
    return 1;
}
catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or InvalidDataException
                           or InvalidOperationException or KeyNotFoundException or HttpRequestException)
{
    Console.Error.WriteLine(ex is HttpRequestException
        ? $"Ollama did not answer ({ex.Message}). Is it running? Try: ollama serve"
        : ex.Message);
    return 1;
}
