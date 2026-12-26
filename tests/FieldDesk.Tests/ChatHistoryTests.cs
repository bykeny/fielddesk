using System.Text.Json;
using System.Text.Json.Nodes;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features;
using FieldDesk.Api.Features.Agent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace FieldDesk.Tests;

public class ChatHistoryTests(PostgresFixture postgres)
{
    // Any bytes work. These give a "+" and a "/" in base64, which are easy to damage.
    private static readonly byte[] Signature = [0xFB, 0xEF, 0xFF, 0x00, 0x10, 0x83];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>
    /// Uses the real SDK client for both requests. The SDK replaces a lost signature with a dummy one without any
    /// error, so only the exact bytes in the second request prove that it survived.
    /// </summary>
    [Fact]
    public async Task The_next_request_after_loading_repeats_exactly_what_Gemini_returned()
    {
        var modelParts = JsonNode.Parse(
            $$"""
            [
              { "text": "I will check." },
              {
                "functionCall": { "id": "call-1", "name": "SearchManuals", "args": { "query": "E-204 \"SIM\"", "extra": null } },
                "thoughtSignature": "{{Convert.ToBase64String(Signature)}}"
              },
              { "functionCall": { "id": "call-2", "name": "GetDeviceStatus", "args": {} } }
            ]
            """)!;
        await using var gemini = await FakeGeminiServer.StartAsync(
            $$"""
            {
              "candidates": [{ "content": { "role": "model", "parts": {{modelParts}} }, "finishReason": "STOP" }],
              "usageMetadata": { "promptTokenCount": 10, "candidatesTokenCount": 5, "totalTokenCount": 15 }
            }
            """, Cancel);
        using var client = GeminiClient.Create("not-a-real-key", gemini.Url)!;
        using var chat = client.AsIChatClient("test-model");
        List<ChatMessage> messages = [new(ChatRole.System, "Rules"), new(ChatRole.User, "Ticket")];
        messages.AddRange((await chat.GetResponseAsync(messages, cancellationToken: Cancel)).Messages);
        messages.Add(new ChatMessage(ChatRole.Tool,
        [
            new FunctionResultContent("call-1", JsonSerializer.SerializeToElement(new { sections = new[] { "one" } })),
            new FunctionResultContent("call-2", "status")
        ]));

        var loaded = ChatHistory.FromJson(await SaveAndLoadAsync(ChatHistory.ToJson(messages)));
        await chat.GetResponseAsync(loaded, cancellationToken: Cancel);

        var contents = gemini.Requests[1]["contents"]!.AsArray();
        Assert.Equal(["user", "model", "user"], contents.Select(c => (string)c!["role"]!));
        var sent = contents[1]!["parts"]!.AsArray();
        Assert.Equal(3, sent.Count);
        Assert.Equal("I will check.", (string)sent[0]!["text"]!);
        AssertSameCall(modelParts[1]!, sent[1]!);
        Assert.Equal(Signature, Convert.FromBase64String((string)sent[1]!["thoughtSignature"]!));
        AssertSameCall(modelParts[2]!, sent[2]!);
        // Gemini signs only the first of several parallel calls, so the second must stay unsigned.
        Assert.Null(sent[2]!["thoughtSignature"]);

        var results = contents[2]!["parts"]!.AsArray().Select(p => p!["functionResponse"]!).ToList();
        Assert.Equal(["call-1", "call-2"], results.Select(r => (string)r["id"]!));
        Assert.Equal(["SearchManuals", "GetDeviceStatus"], results.Select(r => (string)r["name"]!));
        Assert.Equal("one", (string)results[0]["response"]!["result"]!["sections"]![0]!);
    }

    private static void AssertSameCall(JsonNode expected, JsonNode actual) =>
        Assert.True(
            JsonNode.DeepEquals(expected["functionCall"], actual["functionCall"]),
            $"Expected {expected["functionCall"]}, but sent {actual["functionCall"]}");

    /// <summary>Through the real column, because its type decides whether the key order survives.</summary>
    private async Task<string> SaveAndLoadAsync(string json)
    {
        var database = postgres.NewDatabase();
        await using (var db = PostgresFixture.CreateContext(database))
        {
            await db.Database.MigrateAsync(Cancel);
            db.AgentRuns.Add(new AgentRun
            {
                Ticket = new Ticket { Subject = "Test", CustomerEmail = "a@b.example" },
                Model = "test-model",
                PromptVersion = "1",
                ChatHistory = json
            });
            await db.SaveChangesAsync(Cancel);
        }

        await using var reader = PostgresFixture.CreateContext(database);
        return await reader.AgentRuns.Select(r => r.ChatHistory).SingleAsync(Cancel);
    }
}
