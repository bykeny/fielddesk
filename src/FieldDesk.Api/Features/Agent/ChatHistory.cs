using System.Text.Json;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;

namespace FieldDesk.Api.Features.Agent;

/// <summary>Converts the messages of a run to JSON and back.</summary>
public static class ChatHistory
{
    /// <summary>
    /// The result of an accepted ResetDevice call while the run is paused. The model never sees it, because
    /// ReplaceResetResult puts the real result in its place before the run continues.
    /// </summary>
    public const string WaitingForApproval = "waiting_for_approval";

    public static string ToJson(List<ChatMessage> messages) =>
        JsonSerializer.Serialize(messages, AIJsonUtilities.DefaultOptions);

    public static List<ChatMessage> FromJson(string json)
    {
        var messages = JsonSerializer.Deserialize<List<ChatMessage>>(json, AIJsonUtilities.DefaultOptions) ?? [];
        messages.ForEach(KeepParallelCallsUnsigned);
        return messages;
    }

    /// <summary>Every tool call in order, including refused ones.</summary>
    public static List<ToolCall> GetToolCalls(string json)
    {
        var messages = FromJson(json);
        return messages.SelectMany((_, index) => GetCallsWithResults(messages, index))
            .Select(c => new ToolCall(c.Call.Name, c.Call.Arguments, GetError(c.Result)))
            .ToList();
    }

    /// <summary>
    /// The calls of one message, with their results from the next one. Matched by position and not by call ID, because
    /// Gemini could use an ID again. AgentTools adds one result for every call, in the same order.
    /// </summary>
    public static List<(FunctionCallContent Call, object? Result)> GetCallsWithResults(
        List<ChatMessage> messages, int index)
    {
        var results = messages.ElementAtOrDefault(index + 1)?.Contents.OfType<FunctionResultContent>().ToList() ?? [];
        return messages[index].Contents.OfType<FunctionCallContent>()
            .Select((call, position) => (call, results.ElementAtOrDefault(position)?.Result))
            .ToList();
    }

    /// <summary>
    /// Replaces the result of the proposed reset and nothing else. The run paused right after that call, so it is in
    /// the last message.
    /// </summary>
    public static string ReplaceResetResult(string json, JsonElement result)
    {
        var messages = FromJson(json);
        var waiting = messages.Count < 2
            ? []
            : GetCallsWithResults(messages, messages.Count - 2).Index()
                .Where(c => c.Item.Call.Name == ToolCatalog.ResetDevice && IsWaiting(c.Item.Result))
                .Select(c => c.Index)
                .ToList();
        if (waiting is not [var position])
        {
            throw new InvalidOperationException($"Expected one result that waits for approval, but found {waiting.Count}.");
        }

        messages[^1].Contents.OfType<FunctionResultContent>().ElementAt(position).Result = result;
        return ToJson(messages);
    }

    private static bool IsWaiting(object? result) =>
        result is JsonElement { ValueKind: JsonValueKind.Object } element
        && element.TryGetProperty("status", out var status) && status.ValueEquals(WaitingForApproval);

    private static string? GetError(object? result) =>
        result is JsonElement { ValueKind: JsonValueKind.Object } element && element.TryGetProperty("error", out var error)
            ? error.GetString()
            : null;

    /// <summary>
    /// Gemini rejects a function call whose thought signature is missing. The SDK keeps the signature as a separate
    /// reasoning content directly after the call, which is saved like any other content. For parallel calls Gemini
    /// signs only the first. The SDK would send a dummy signature for the others, so give it the unsigned part itself.
    /// </summary>
    private static void KeepParallelCallsUnsigned(ChatMessage message)
    {
        var foundSignedCall = false;
        for (var i = 0; i < message.Contents.Count; i++)
        {
            if (message.Contents[i] is not FunctionCallContent call)
            {
                continue;
            }

            if (message.Contents.ElementAtOrDefault(i + 1) is TextReasoningContent { ProtectedData: not null })
            {
                foundSignedCall = true;
            }
            else if (foundSignedCall)
            {
                call.RawRepresentation = new Part
                {
                    FunctionCall = new FunctionCall
                    {
                        Id = call.CallId,
                        Name = call.Name,
                        // The SDK declares the values as not null, but JSON null is a valid argument.
                        Args = call.Arguments?.ToDictionary(a => a.Key, a => a.Value!)
                    }
                };
            }
        }
    }
}
