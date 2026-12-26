using System.Text.Json;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;

namespace FieldDesk.Api.Features.Agent;

/// <summary>Converts the messages of a run to JSON and back.</summary>
public static class ChatHistory
{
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
        var contents = FromJson(json).SelectMany(m => m.Contents).ToList();
        // Not a dictionary by call ID, because Gemini could repeat an ID in a later response.
        var results = contents.OfType<FunctionResultContent>().ToLookup(r => r.CallId);
        return contents.OfType<FunctionCallContent>()
            .Select(call => new ToolCall(
                call.Name, call.Arguments,
                results[call.CallId].Select(r => GetError(r.Result)).FirstOrDefault(e => e is not null)))
            .ToList();
    }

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
