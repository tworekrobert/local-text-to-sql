using System.Net;
using Microsoft.Extensions.AI;

namespace TextToSql.Tests;

public sealed class LocalModelTests
{
    [Fact]
    public async Task A_model_ollama_does_not_have_says_to_pull_it()
    {
        var model = new LocalModel(new MissingModelChat(), "qwen2.5-coder:14b", 8192, 1024, null);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => model.AskAsync("How many schools are there?", CancellationToken.None));

        Assert.Equal("Model qwen2.5-coder:14b is not pulled. Run: ollama pull qwen2.5-coder:14b", error.Message);
    }

    /// <summary>Fails the way OllamaSharp does when Ollama answers 404 for an unknown model.</summary>
    private sealed class MissingModelChat : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new HttpRequestException("Response status code does not indicate success: 404 (Not Found).", null, HttpStatusCode.NotFound);

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
