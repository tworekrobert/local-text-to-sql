using Microsoft.Extensions.AI;

namespace TextToSql.Tests;

/// <summary>Answers with the given replies in order and keeps every conversation it was sent.</summary>
internal sealed class ScriptedChat(params string[] replies) : IChatClient
{
    private readonly Queue<string> queue = new(replies);

    /// <summary>A reply the way models write SQL: in a fenced block.</summary>
    public static string Sql(string query) => $"```sql\n{query}\n```";

    public List<List<ChatMessage>> Sent { get; } = [];

    public List<ChatOptions?> Options { get; } = [];

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Sent.Add(messages.ToList());
        Options.Add(options);
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, queue.Dequeue())));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
