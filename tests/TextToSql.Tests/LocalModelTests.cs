using System.Net;
using Microsoft.Extensions.AI;
using OllamaSharp.Models.Exceptions;

namespace TextToSql.Tests;

public sealed class LocalModelTests
{
    [Fact]
    public async Task A_model_ollama_does_not_have_says_to_pull_it()
    {
        // OllamaSharp's error when Ollama answers 404 for an unknown model.
        var error = await AskFailing(new HttpRequestException("Response status code does not indicate success: 404 (Not Found).", null, HttpStatusCode.NotFound));

        Assert.Equal("Model qwen2.5-coder:14b is not pulled. Run: ollama pull qwen2.5-coder:14b", error.Message);
    }

    [Fact]
    public async Task A_refused_request_keeps_ollamas_reason()
    {
        // What OllamaSharp throws for a 400, here --thinking on for a model without a thinking mode.
        var error = await AskFailing(new OllamaException("\"qwen2.5-coder:14b\" does not support thinking"));

        Assert.Equal("Ollama refused the request for qwen2.5-coder:14b: \"qwen2.5-coder:14b\" does not support thinking", error.Message);
    }

    [Fact]
    public async Task A_server_error_does_not_ask_whether_ollama_is_running()
    {
        var error = await AskFailing(new HttpRequestException("Response status code does not indicate success: 500 (Internal Server Error).", null, HttpStatusCode.InternalServerError));

        Assert.Equal("Ollama answered 500 for qwen2.5-coder:14b. Its log says why.", error.Message);
    }

    private static Task<InvalidOperationException> AskFailing(Exception failure)
    {
        var model = new LocalModel(new FailingChat(failure), "qwen2.5-coder:14b", 8192, 1024, null);
        return Assert.ThrowsAsync<InvalidOperationException>(() => model.AskAsync("How many schools are there?", CancellationToken.None));
    }

    private sealed class FailingChat(Exception failure) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw failure;

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
