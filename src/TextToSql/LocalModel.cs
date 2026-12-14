using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OllamaSharp.Models;
using OllamaSharp.Models.Exceptions;

namespace TextToSql;

/// <summary>Temperature above 0 with a fixed seed: varied answers that are still reproducible.</summary>
public sealed record Sampling(float Temperature, long Seed);

public sealed record ModelReply(string Text, TimeSpan Took, long? PromptTokens, long? ReplyTokens);

/// <summary>Where the loaded model sits: share of its memory on the GPU, and the context it was loaded with.</summary>
public sealed record GpuFit(double GpuShare, int ContextLength);

/// <summary>A model served by the local Ollama. Temperature 0 unless a rung asks for sampling.</summary>
public sealed class LocalModel
{
    private readonly OllamaApiClient? ollama;
    private readonly IChatClient chat;

    /// <summary>
    /// Longest wait for one model call. The HTTP client's own default, 100 seconds, is shorter than a
    /// thinking model's slowest answers (qwen3:14b took 92 s on BIRD, then one ran past 100 s).
    /// </summary>
    public static readonly TimeSpan CallLimit = TimeSpan.FromMinutes(10);

    public LocalModel(Uri endpoint, string tag, int contextLength, int replyLimit, bool? thinking)
        : this(new OllamaApiClient(new HttpClient { BaseAddress = endpoint, Timeout = CallLimit }, tag), tag, contextLength, replyLimit, thinking)
    {
    }

    /// <summary>Any chat client; tests pass one with scripted replies.</summary>
    internal LocalModel(IChatClient chat, string tag, int contextLength, int replyLimit, bool? thinking)
    {
        this.chat = chat;
        ollama = chat as OllamaApiClient;
        Tag = tag;
        ContextLength = contextLength;
        ReplyLimit = replyLimit;
        Thinking = thinking;
    }

    public string Tag { get; }

    public int ContextLength { get; }

    /// <summary>Most tokens a reply may use. Reasoning models spend these on thinking too.</summary>
    public int ReplyLimit { get; }

    /// <summary>Null leaves the model's own default; only reasoning models accept false.</summary>
    public bool? Thinking { get; }

    private OllamaApiClient Ollama => ollama ?? throw new InvalidOperationException("Not an Ollama model.");

    public Task<string> OllamaVersionAsync(CancellationToken ct) => Ollama.GetVersionAsync(ct);

    /// <summary>The digest pins the exact weights, so a score can be traced back to them.</summary>
    public async Task<string> DigestAsync(CancellationToken ct)
    {
        var models = await Ollama.ListLocalModelsAsync(ct);
        var model = models.FirstOrDefault(m => m.Name == Tag || m.Name == Tag + ":latest")
            ?? throw new InvalidOperationException($"Model {Tag} is not pulled. Run: ollama pull {Tag}");
        return model.Digest;
    }

    /// <summary>Null when the model is not loaded right now.</summary>
    public async Task<GpuFit?> GpuFitAsync(CancellationToken ct)
    {
        var running = await Ollama.ListRunningModelsAsync(ct);
        var model = running.FirstOrDefault(m => m.Name == Tag || m.Name == Tag + ":latest");
        return model is null || model.Size == 0 ? null : new GpuFit((double)model.SizeVram / model.Size, model.ContextLength);
    }

    public Task<ModelReply> AskAsync(string prompt, CancellationToken ct) =>
        AskAsync([new ChatMessage(ChatRole.User, prompt)], ct);

    /// <summary>A whole conversation, for follow-ups such as asking the model to repair its query.</summary>
    public async Task<ModelReply> AskAsync(IList<ChatMessage> conversation, CancellationToken ct, Sampling? sampling = null)
    {
        var options = new ChatOptions { Temperature = sampling?.Temperature ?? 0f, Seed = sampling?.Seed, MaxOutputTokens = ReplyLimit }
            .AddOllamaOption(OllamaOption.NumCtx, ContextLength);
        if (Thinking is { } thinking)
        {
            // Sent as Ollama's own think flag, a plain true or false. The generic reasoning-effort setting
            // would send "medium", a level only gpt-oss understands.
            options.AddOllamaOption(OllamaOption.Think, thinking);
        }

        var clock = Stopwatch.StartNew();
        ChatResponse response;
        try
        {
            response = await chat.GetResponseAsync(conversation, options, ct);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // Ollama answers 404 for a model it does not have, and the exception keeps only the status code.
            throw new InvalidOperationException($"Model {Tag} is not pulled. Run: ollama pull {Tag}", ex);
        }
        catch (OllamaException ex)
        {
            // OllamaSharp turns a 400 into this, with Ollama's own reason, e.g. a model without a thinking mode.
            throw new InvalidOperationException($"Ollama refused the request for {Tag}: {ex.Message}", ex);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is { } status)
        {
            // Ollama is running and answered, often 500 when the model fails to load. The reason is in its log.
            throw new InvalidOperationException($"Ollama answered {(int)status} for {Tag}. Its log says why.", ex);
        }
        return new ModelReply(response.Text, clock.Elapsed, response.Usage?.InputTokenCount, response.Usage?.OutputTokenCount);
    }
}
