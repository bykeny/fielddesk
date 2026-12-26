using System.Text.Json;
using FieldDesk.Api.Features.Agent;
using Microsoft.Extensions.AI;

namespace FieldDesk.Tests;

/// <summary>Never calls Gemini. Answers every request with the next response of the script.</summary>
public sealed class ScriptedChatClient(params Func<ChatResponse>[] script) : IChatClient
{
    public List<(List<ChatMessage> Messages, ChatOptions Options)> Requests { get; } = [];

    /// <summary>Runs before each answer, for example to look at the database at that moment.</summary>
    public Func<List<ChatMessage>, Task>? OnRequest { get; set; }

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken)
    {
        var sent = messages.ToList();
        // A copy, because the caller may change the list afterwards.
        Requests.Add((ChatHistory.FromJson(ChatHistory.ToJson(sent)), options!));
        if (OnRequest is not null)
        {
            await OnRequest(sent);
        }

        return Requests.Count <= script.Length
            ? script[Requests.Count - 1]()
            : throw new InvalidOperationException("The script has no more responses.");
    }

    public static Func<ChatResponse> Reply(params AIContent[] contents) => () =>
        new ChatResponse(new ChatMessage(ChatRole.Assistant, contents))
        {
            Usage = new UsageDetails { InputTokenCount = 100, OutputTokenCount = 20, ReasoningTokenCount = 5 }
        };

    public static Func<ChatResponse> Fail(Exception exception) => () => throw exception;

    /// <summary>Like the SDK: arguments are JSON elements, and the original part is in RawRepresentation.</summary>
    public static FunctionCallContent Call(string name, object? arguments = null, string? id = null) =>
        new(id ?? $"{name}-{Guid.NewGuid():N}", name,
            JsonSerializer.SerializeToElement(arguments ?? new { }).EnumerateObject()
                .ToDictionary(p => p.Name, p => (object?)p.Value.Clone()))
        {
            RawRepresentation = new object()
        };

    /// <summary>The results of the last request, by tool call ID.</summary>
    public Dictionary<string, JsonElement> LastResults() =>
        Requests[^1].Messages[^1].Contents.OfType<FunctionResultContent>()
            .ToDictionary(r => r.CallId, r => (JsonElement)r.Result!);

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey) => null;

    public void Dispose()
    {
    }
}
