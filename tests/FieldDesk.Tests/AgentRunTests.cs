using System.Net;
using System.Text.Json;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features;
using FieldDesk.Api.Features.Agent;
using Google.GenAI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using static FieldDesk.Tests.ScriptedChatClient;

namespace FieldDesk.Tests;

/// <summary>The loop: saving, reminders, limits and failures.</summary>
public class AgentRunTests(PostgresFixture postgres)
{
    private static readonly object Escalation = new { reason = "Not covered.", category = "other", urgency = "low" };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_draft_run_saves_the_message_citations_triage_tokens_and_statuses()
    {
        string? sourceKey = null;
        var chat = new ScriptedChatClient(
            Reply(Call("SearchManuals", new { query = "E-204" })),
            () => Reply(Call("SubmitDraft", new
            {
                body = "Reseat the SIM.", source_keys = new[] { sourceKey }, category = "connectivity", urgency = "high"
            }))());
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);
        chat.OnRequest = _ =>
        {
            if (chat.Requests.Count == 2)
            {
                sourceKey = (string?)FirstSection(chat.LastResults().Values.Single()).GetProperty("source_key").GetString();
            }

            return Task.CompletedTask;
        };

        var run = await host.RunAsync();

        Assert.Equal((AgentRunStatus.Completed, AgentOutcome.Draft, 2), (run.Status, run.Outcome!.Value, run.StepCount));
        // 20 output and 5 thinking tokens for each of the two calls.
        Assert.Equal((200, 50), (run.InputTokens, run.OutputTokens));
        Assert.Equal(("gemini-3.5-flash-lite", AgentPrompt.Version), (run.Model, run.PromptVersion));
        Assert.NotNull(run.FinishedAt);
        Assert.Null(run.Error);
        Assert.Equal(
            (TicketStatus.DraftReady, "connectivity", "high"), (run.Ticket.Status, run.Ticket.Category, run.Ticket.Urgency));

        var message = Assert.Single(await host.GetAiMessagesAsync());
        Assert.Equal((run.Id, MessageStatus.Draft, "Reseat the SIM."), (message.AgentRunId, message.Status, message.Body));
        var citation = Assert.Single(message.Citations);
        await using var db = PostgresFixture.CreateContext(host.Database);
        var chunk = await db.ManualChunks.SingleAsync(c => c.SourceKey == sourceKey, Cancel);
        Assert.Equal((chunk.Id, chunk.SourceKey, chunk.Content), (citation.ChunkId, citation.SourceKey, citation.QuotedText));
    }

    [Fact]
    public async Task Each_later_request_is_built_from_the_saved_history()
    {
        var chat = new ScriptedChatClient(
            Reply(Call("GetDeviceStatus")),
            Reply(new TextContent("Thinking aloud.") { RawRepresentation = new object() }),
            Reply(Call("Escalate", Escalation)));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);
        chat.OnRequest = async messages =>
        {
            await using var db = PostgresFixture.CreateContext(host.Database);
            var saved = await db.AgentRuns.Select(r => r.ChatHistory).SingleAsync(Cancel);
            Assert.Equal(saved, ChatHistory.ToJson(messages));
            // The script sets this on every content. It is never saved, so finding one means an object from memory.
            Assert.All(messages.SelectMany(m => m.Contents), c => Assert.Null(c.RawRepresentation));
        };

        var run = await host.RunAsync();

        Assert.Null(run.Error);
        Assert.Equal(3, chat.Requests.Count);
        Assert.Equal([2, 4, 6], chat.Requests.Select(r => r.Messages.Count));
    }

    [Fact]
    public async Task Two_calls_in_one_response_get_two_results()
    {
        var chat = new ScriptedChatClient(
            Reply(Call("SearchManuals", new { query = "E-204" }, "a"), Call("GetDeviceStatus", id: "b")),
            Reply(Call("Escalate", Escalation)));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);

        await host.RunAsync();

        var results = chat.LastResults();
        Assert.Equal(["a", "b"], results.Keys);
        Assert.Equal(5, results["a"].GetProperty("sections").GetArrayLength());
        Assert.Equal("3.2.0", results["b"].GetProperty("firmware_version").GetString());
        // Seen at 15:20 the day before Devices:AsOf (09:00).
        Assert.Equal(1060, results["b"].GetProperty("minutes_since_last_seen").GetInt32());
    }

    [Fact]
    public async Task The_first_request_has_the_ticket_and_sections_but_no_email_address()
    {
        var chat = new ScriptedChatClient(Reply(Call("Escalate", Escalation)));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);

        await host.RunAsync();

        var (messages, options) = Assert.Single(chat.Requests);
        Assert.Equal([ChatRole.System, ChatRole.User], messages.Select(m => m.Role));
        Assert.Equal(AgentPrompt.Text, messages[0].Text);
        Assert.Contains("The tracker shows a code.", messages[1].Text);
        Assert.Equal(5, messages[1].Text.Split("\"source_key\"").Length - 1);
        Assert.DoesNotContain(AgentTestHost.CustomerEmail, ChatHistory.ToJson(messages));
        Assert.Same(ChatToolMode.RequireAny, options.ToolMode);
    }

    [Fact]
    public async Task The_step_limit_escalates()
    {
        var chat = new ScriptedChatClient(
            Enumerable.Repeat(Reply(Call("GetDeviceStatus")), AgentRunner.MaxSteps + 1).ToArray());
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);

        var run = await host.RunAsync();

        Assert.Equal(8, chat.Requests.Count);
        Assert.Equal((AgentRunStatus.Escalated, AgentOutcome.Escalate, 8), (run.Status, run.Outcome!.Value, run.StepCount));
        Assert.Contains("8 steps", run.EscalationReason);
        Assert.Equal(TicketStatus.Escalated, run.Ticket.Status);
    }

    [Fact]
    public async Task A_final_tool_in_the_last_step_still_counts()
    {
        var chat = new ScriptedChatClient(
            [.. Enumerable.Repeat(Reply(Call("GetDeviceStatus")), 7), Reply(Call("Escalate", Escalation))]);
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);

        Assert.Equal("Not covered.", (await host.RunAsync()).EscalationReason);
    }

    [Fact]
    public async Task A_second_reply_without_a_tool_call_escalates()
    {
        // The second one is what the SDK returns for a blocked response.
        var chat = new ScriptedChatClient(Reply(new TextContent("Hello.")), Reply(new ErrorContent("Blocked")));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);

        var run = await host.RunAsync();

        Assert.Equal((AgentRunStatus.Escalated, TicketStatus.Escalated), (run.Status, run.Ticket.Status));
        Assert.Contains("without choosing a tool", run.EscalationReason);
        Assert.Contains("did not call a tool", chat.Requests[1].Messages[^1].Text);
    }

    [Fact]
    public async Task After_a_reminder_the_run_can_still_succeed()
    {
        var chat = new ScriptedChatClient(Reply(), Reply(Call("Escalate", Escalation)));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);

        Assert.Equal("Not covered.", (await host.RunAsync()).EscalationReason);
    }

    public static TheoryData<Exception, string> Failures => new()
    {
        { new ApiException("Quota exceeded", 429), "rate limit" },
        { new HttpRequestException("No connection"), "No connection" },
        { new TaskCanceledException(), "did not answer in time" },
        { new InvalidOperationException("private detail"), "Unexpected error" }
    };

    [Theory]
    [MemberData(nameof(Failures), DisableDiscoveryEnumeration = true)]
    public async Task A_failure_frees_the_ticket_and_it_can_be_run_again(Exception failure, string error)
    {
        var chat = new ScriptedChatClient(
            Reply(Call("GetDeviceStatus")), Fail(failure), Reply(Call("Escalate", Escalation)));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);

        var failed = await host.RunAsync();

        Assert.Equal((AgentRunStatus.Failed, null, 1), (failed.Status, failed.Outcome, failed.StepCount));
        Assert.Contains(error, failed.Error);
        Assert.DoesNotContain("private detail", failed.Error);
        Assert.NotNull(failed.FinishedAt);
        Assert.Equal(TicketStatus.New, failed.Ticket.Status);

        var second = await host.RunAsync();
        Assert.NotEqual(failed.Id, second.Id);
        Assert.Equal(AgentRunStatus.Escalated, second.Status);
    }

    [Fact]
    public async Task The_endpoint_refuses_unknown_and_already_handled_tickets()
    {
        var chat = new ScriptedChatClient(Reply(Call("Escalate", Escalation)));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);

        Assert.Equal(HttpStatusCode.NotFound, (await host.PostRunAsync(Guid.NewGuid())).StatusCode);
        await host.RunAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await host.PostRunAsync()).StatusCode);
        Assert.Single(chat.Requests);
    }

    [Fact]
    public async Task Without_a_key_the_endpoint_returns_503_and_the_ticket_stays_New()
    {
        await using var host = await AgentTestHost.StartAsync(postgres, chat: null, AgentTestHost.OtherSerial);

        using var response = await host.PostRunAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("Gemini API key", await response.Content.ReadAsStringAsync(Cancel));
        await using var db = PostgresFixture.CreateContext(host.Database);
        Assert.Equal(TicketStatus.New, (await db.Tickets.SingleAsync(t => t.Id == host.TicketId, Cancel)).Status);
        Assert.Empty(await db.AgentRuns.ToListAsync(Cancel));
    }

    /// <summary>The scripted client ignores most options, so check what the real one sends.</summary>
    [Fact]
    public async Task The_real_client_sends_the_tools_requires_one_and_asks_for_medium_thinking()
    {
        await using var gemini = await FakeGeminiServer.StartAsync(
            """
            { "candidates": [{ "content": { "role": "model", "parts": [{ "functionCall": { "name": "Escalate",
              "args": { "reason": "Not covered.", "category": "other", "urgency": "low" } } }] }, "finishReason": "STOP" }] }
            """, Cancel);
        using var client = GeminiClient.Create("not-a-real-key", gemini.Url)!;
        using var chat = client.AsIChatClient("test-model");
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);

        var run = await host.RunAsync();

        Assert.Equal((null, "Not covered."), (run.Error, run.EscalationReason));
        // This response had no call ID, so the run must have added one.
        var history = ChatHistory.FromJson(run.ChatHistory);
        var call = Assert.Single(history.SelectMany(m => m.Contents).OfType<FunctionCallContent>());
        Assert.StartsWith("call-", call.CallId);
        Assert.Equal(call.CallId, history[^1].Contents.OfType<FunctionResultContent>().Single().CallId);
        var request = Assert.Single(gemini.Requests);
        Assert.Equal("ANY", (string)request["toolConfig"]!["functionCallingConfig"]!["mode"]!);
        Assert.Equal("medium", (string)request["generationConfig"]!["thinkingConfig"]!["thinkingLevel"]!, ignoreCase: true);
        var tools = request["tools"]![0]!["functionDeclarations"]!.AsArray();
        Assert.Equal(6, tools.Count);
        var escalate = tools.Single(t => (string)t!["name"]! == "Escalate")!["parametersJsonSchema"]!;
        Assert.Equal(["reason", "category", "urgency"], escalate["required"]!.AsArray().Select(r => (string)r!));
    }

    private static JsonElement FirstSection(JsonElement result) => result.GetProperty("sections")[0];
}
