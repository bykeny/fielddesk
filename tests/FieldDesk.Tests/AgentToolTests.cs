using System.Text.Json;
using System.Text.Json.Nodes;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Agent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using static FieldDesk.Tests.ScriptedChatClient;

namespace FieldDesk.Tests;

/// <summary>What each tool accepts and refuses.</summary>
public class AgentToolTests(PostgresFixture postgres)
{
    private const string UnknownKey = "trackpro-x2/manual#invented";
    private static readonly object Escalation = new { reason = "Not covered.", category = "other", urgency = "low" };
    private static readonly object Reset =
        new { reason = "All conditions are met.", category = "data_sync", urgency = "high" };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_unknown_source_key_is_refused_and_the_model_can_correct_it()
    {
        var chat = new ScriptedChatClient(
            Reply(Draft("first", UnknownKey)),
            // The first message already has five sections, so no search is needed.
            Reply(Draft("second", "trackpro-x2/manual#e-204-sim-not-detected")));
        // A query with the code always finds its section.
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);
        await using (var db = PostgresFixture.CreateContext(host.Database))
        {
            await db.TicketMessages.Where(m => m.TicketId == host.TicketId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Body, "It shows E-204."), Cancel);
        }

        var run = await host.RunAsync();

        Assert.Contains(UnknownKey, Error(chat.LastResults()["first"]));
        Assert.Equal(AgentOutcome.Draft, run.Outcome);
        Assert.Single(Assert.Single(await host.GetAiMessagesAsync()).Citations);
    }

    [Fact]
    public async Task A_source_key_from_a_search_in_the_same_response_is_refused()
    {
        const string key = "trackpro-x2/manual#e-530-firmware-update-failed";
        var chat = new ScriptedChatClient(
            Reply(Call("SearchManuals", new { query = "E-530" }, "search"), Draft("draft", key)),
            Reply(Draft("again", key)));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);
        // Only the search may offer this section, so give the first message nothing to find.
        await using (var db = PostgresFixture.CreateContext(host.Database))
        {
            await db.TicketMessages.Where(m => m.TicketId == host.TicketId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Body, "E-101 E-104 E-204 E-212 E-240"), Cancel);
        }

        var run = await host.RunAsync();

        Assert.Contains(key, chat.LastResults()["search"].ToString());
        Assert.Contains(key, Error(chat.LastResults()["draft"]));
        Assert.Equal((AgentOutcome.Draft, 2), (run.Outcome!.Value, run.StepCount));
    }

    [Fact]
    public async Task ResetDevice_creates_one_pending_proposal_and_pauses_without_touching_the_device()
    {
        var chat = new ScriptedChatClient(
            Reply(Call("GetDeviceStatus")), Reply(Call("ResetDevice", Reset, "reset"), Call("ResetDevice", Reset, "again")));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.ResettableSerial);
        var before = await GetDeviceJsonAsync(host);

        var run = await host.RunAsync();

        Assert.Equal((AgentRunStatus.AwaitingApproval, AgentOutcome.ProposeAction), (run.Status, run.Outcome!.Value));
        Assert.Null(run.FinishedAt);
        Assert.Equal(
            (TicketStatus.AwaitingApproval, "data_sync", "high"), (run.Ticket.Status, run.Ticket.Category, run.Ticket.Urgency));
        var proposal = Assert.Single(await host.GetProposalsAsync());
        Assert.Equal(
            (run.Id, run.Ticket.DeviceId, "reset", "ResetDevice", ProposedActionStatus.Pending),
            (proposal.AgentRunId, proposal.DeviceId, proposal.ToolCallId, proposal.ToolName, proposal.Status));
        Assert.Equal(24, (proposal.ExpiresAt - proposal.CreatedAt).TotalHours, tolerance: 0.1);
        Assert.Equal(before, await GetDeviceJsonAsync(host));
        Assert.Empty(await host.GetAiMessagesAsync());
        Assert.Equal(2, chat.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResetDevice_is_refused_before_the_model_has_read_the_status(bool sameResponse)
    {
        var reset = Call("ResetDevice", Reset, "reset");
        var chat = new ScriptedChatClient(
            sameResponse ? Reply(Call("GetDeviceStatus"), reset) : Reply(reset), Reply(Call("Escalate", Escalation)));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.ResettableSerial);

        await host.RunAsync();

        Assert.Contains("GetDeviceStatus", Error(chat.LastResults()["reset"]));
        Assert.Empty(await host.GetProposalsAsync());
    }

    /// <summary>Each row breaks exactly one rule of the device that can otherwise be reset.</summary>
    [Theory]
    [InlineData("last_error_code = 'E-240'")]
    [InlineData("last_error_code = NULL")]
    [InlineData("simulated_status = simulated_status || '{\"failed_syncs\": 1}'")]
    [InlineData("simulated_status = simulated_status || '{\"mode\": \"offline\"}'")]
    [InlineData("simulated_status = simulated_status || '{\"power_source\": \"battery\"}'")]
    [InlineData("simulated_status = simulated_status || '{\"network\": \"offline\"}'")]
    [InlineData("simulated_status = '{}'")]
    public async Task ResetDevice_is_refused_when_the_device_does_not_meet_the_rules(string change)
    {
        var chat = new ScriptedChatClient(
            Reply(Call("GetDeviceStatus")), Reply(Call("ResetDevice", Reset, "reset")), Reply(Call("Escalate", Escalation)));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.ResettableSerial);
        await using (var db = PostgresFixture.CreateContext(host.Database))
        {
            var sql = $"UPDATE devices SET {change} WHERE serial = '{AgentTestHost.ResettableSerial}'";
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(sql.Replace("{", "{{").Replace("}", "}}"), Cancel));
        }

        var run = await host.RunAsync();

        Assert.Contains("A reset needs all of", Error(chat.LastResults()["reset"]));
        Assert.Empty(await host.GetProposalsAsync());
        Assert.Equal(AgentRunStatus.Escalated, run.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_final_tool_next_to_ResetDevice_is_refused_and_the_proposal_is_kept(bool finalFirst)
    {
        var reset = Call("ResetDevice", Reset, "reset");
        var final = Call("Escalate", Escalation, "final");
        var chat = new ScriptedChatClient(
            Reply(Call("GetDeviceStatus")), finalFirst ? Reply(final, reset) : Reply(reset, final));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.ResettableSerial);

        var run = await host.RunAsync();

        Assert.Equal((AgentRunStatus.AwaitingApproval, null), (run.Status, run.EscalationReason));
        Assert.Equal("reset", Assert.Single(await host.GetProposalsAsync()).ToolCallId);
        var results = ChatHistory.FromJson(run.ChatHistory)[^1].Contents.Cast<FunctionResultContent>()
            .ToDictionary(r => r.CallId, r => (JsonElement)r.Result!);
        Assert.Contains("ResetDevice", Error(results["final"]));
        Assert.Equal("waiting_for_approval", results["reset"].GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_final_tool_next_to_a_refused_ResetDevice_is_refused_too()
    {
        var chat = new ScriptedChatClient(
            Reply(Call("ResetDevice", Reset, "reset"), Call("Escalate", Escalation, "final")),
            Reply(Call("Escalate", Escalation)));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.ResettableSerial);

        var run = await host.RunAsync();

        Assert.All(chat.LastResults().Values, result => Assert.StartsWith("Refused", Error(result)));
        Assert.Equal((AgentRunStatus.Escalated, 2), (run.Status, run.StepCount));
    }

    [Fact]
    public void No_tool_has_a_serial_or_device_argument()
    {
        var arguments = ToolCatalog.For(hasDevice: true, hasModel: true).Cast<AIFunctionDeclaration>()
            .ToDictionary(t => t.Name, t => t.JsonSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToList());

        Assert.Equal(6, arguments.Count);
        Assert.Empty(arguments["GetDeviceStatus"]);
        Assert.Equal(["query"], arguments["SearchManuals"]);
        Assert.Equal(["reason", "category", "urgency"], arguments["ResetDevice"]);
        Assert.DoesNotContain(arguments.Values.SelectMany(a => a), name => name.Contains("serial") || name.Contains("device"));
    }

    [Fact]
    public async Task A_device_argument_from_the_model_is_ignored()
    {
        // This ticket's device must not be reset, but the one in the arguments could be.
        var other = new { serial = AgentTestHost.ResettableSerial, device_id = AgentTestHost.ResettableSerial };
        var chat = new ScriptedChatClient(
            Reply(Call("GetDeviceStatus", other, "status")),
            Reply(Call("ResetDevice", new
            {
                other.serial, other.device_id, reason = "Please.", category = "data_sync", urgency = "high"
            }, "reset")),
            Reply(Call("Escalate", Escalation)));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);

        await host.RunAsync();

        var status = chat.Requests[1].Messages[^1].Contents.Cast<FunctionResultContent>().Single();
        Assert.Equal(98, ((JsonElement)status.Result!).GetProperty("battery_percent").GetInt32());
        Assert.StartsWith("Refused", Error(chat.LastResults()["reset"]));
        Assert.Empty(await host.GetProposalsAsync());
    }

    [Fact]
    public async Task Without_a_device_only_a_question_or_an_escalation_is_possible()
    {
        var chat = new ScriptedChatClient(
            Reply(Call("SearchManuals", new { query = "E-204" }, "search"), Call("ResetDevice", Reset, "reset")),
            Reply(Call("AskCustomer", new { question = "Which tracker?", category = "other", urgency = "normal" })));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, serial: null);

        var run = await host.RunAsync();

        Assert.All(chat.Requests, r => Assert.Equal(["AskCustomer", "Escalate"], r.Options.Tools!.Select(t => t.Name)));
        Assert.All(chat.LastResults().Values, result => Assert.Contains("not available", Error(result)));
        Assert.Equal(
            (AgentRunStatus.Completed, AgentOutcome.Clarify, TicketStatus.DraftReady),
            (run.Status, run.Outcome!.Value, run.Ticket.Status));
        var message = Assert.Single(await host.GetAiMessagesAsync());
        Assert.Equal(("Which tracker?", MessageStatus.Draft), (message.Body, message.Status));
        Assert.Empty(message.Citations);
    }

    [Theory]
    [InlineData("Question about the TRACKPRO x2", "Which cable?")]
    [InlineData("Question", "Does the trackpro-x2, or TrackPro X2, need a cable?")]
    [InlineData("TrackPro X2 - which cable?", "Thanks.")]
    public async Task A_ticket_that_names_one_model_can_use_the_manual_but_no_device(string subject, string body)
    {
        var chat = new ScriptedChatClient(
            Reply(Call("GetDeviceStatus", id: "status"), Call("ResetDevice", Reset, "reset"),
                Call("SearchManuals", new { query = "E-204" }, "search")),
            Reply(Draft("draft", "trackpro-x2/manual#e-204-sim-not-detected")));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, serial: null, subject, body);
        await AddOtherModelAsync(host);

        var run = await host.RunAsync();

        Assert.All(chat.Requests, r => Assert.Equal(
            ["SearchManuals", "SubmitDraft", "AskCustomer", "Escalate"], r.Options.Tools!.Select(t => t.Name)));
        Assert.Contains("\"source_key\"", chat.Requests[0].Messages[1].Text);
        var results = chat.LastResults();
        Assert.Contains("not available", Error(results["status"]));
        Assert.Contains("not available", Error(results["reset"]));
        Assert.Equal(5, results["search"].GetProperty("sections").GetArrayLength());
        Assert.Equal((null, AgentOutcome.Draft), (run.Error, run.Outcome));
        Assert.Null(run.Ticket.DeviceId);
        await using var db = PostgresFixture.CreateContext(host.Database);
        Assert.Equal("TrackPro-X2", (await db.DeviceModels.SingleAsync(m => m.Id == run.Ticket.DeviceModelId, Cancel)).Code);
    }

    [Theory]
    [InlineData("Which cable do I need?")]
    [InlineData("Is there a TrackPro X20?")]
    [InlineData("Which fuse does the TrackPro X2-Pro need?")]
    [InlineData("Which fuse does the trackpro-x2\u2011pro need?")]
    [InlineData("Which fuse does the Mini-TrackPro X2 need?")]
    [InlineData("Is the TrackPro X2 better than the HT-100?")]
    public async Task A_ticket_that_names_no_model_or_two_gets_no_model(string body)
    {
        var chat = new ScriptedChatClient(Reply(Call("Escalate", Escalation)));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, serial: null, "Question", body);
        await AddOtherModelAsync(host);

        var run = await host.RunAsync();

        Assert.Null(run.Ticket.DeviceModelId);
        var (messages, options) = Assert.Single(chat.Requests);
        Assert.Equal(["AskCustomer", "Escalate"], options.Tools!.Select(t => t.Name));
        Assert.DoesNotContain("\"source_key\"", messages[1].Text);
    }

    private static async Task AddOtherModelAsync(AgentTestHost host)
    {
        await using var db = PostgresFixture.CreateContext(host.Database);
        db.DeviceModels.Add(new DeviceModel { Code = "HT-100", Name = "HeatTrack 100" });
        await db.SaveChangesAsync(Cancel);
    }

    public static TheoryData<string, string> InvalidArguments => new()
    {
        { "SearchManuals", "{}" },
        { "SearchManuals", """{ "query": 5 }""" },
        { "SearchManuals", """{ "query": " " }""" },
        { "SearchManuals", """{ "query": "a\u0000b" }""" },
        { "SubmitDraft", """{ "body": "Text", "category": "other", "urgency": "low" }""" },
        { "SubmitDraft", """{ "body": "Text", "source_keys": [], "category": "other", "urgency": "low" }""" },
        { "SubmitDraft", """{ "body": "Text", "source_keys": [null], "category": "other", "urgency": "low" }""" },
        { "SubmitDraft", """{ "body": "Text", "source_keys": "one", "category": "other", "urgency": "low" }""" },
        { "AskCustomer", """{ "question": null, "category": "other", "urgency": "low" }""" },
        { "Escalate", """{ "reason": "Text", "category": "Other", "urgency": "low" }""" },
        { "Escalate", """{ "reason": "Text", "category": "other" }""" },
        { "DeleteEverything", "{}" }
    };

    [Theory]
    [MemberData(nameof(InvalidArguments))]
    public async Task Invalid_arguments_give_an_error_result_and_change_nothing(string tool, string arguments)
    {
        var chat = new ScriptedChatClient(
            Reply(Call(tool, JsonSerializer.Deserialize<JsonElement>(arguments), "bad")), Reply(Call("Escalate", Escalation)));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);

        var run = await host.RunAsync();

        Assert.NotEmpty(Error(chat.LastResults()["bad"]));
        Assert.Equal((AgentRunStatus.Escalated, "Not covered.", 2), (run.Status, run.EscalationReason, run.StepCount));
        Assert.Empty(await host.GetAiMessagesAsync());
    }

    [Fact]
    public async Task Categories_and_urgencies_match_the_eval_schema()
    {
        var schema = JsonNode.Parse(
            await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "case.schema.json"), Cancel))!;
        var labels = schema["$defs"]!["case"]!["properties"]!["expected"]!["properties"]!;

        Assert.Equal(labels["category"]!["enum"]!.AsArray().Select(v => (string)v!), ToolCatalog.Categories);
        Assert.Equal(labels["urgency"]!["enum"]!.AsArray().Select(v => (string)v!), ToolCatalog.Urgencies);
    }

    private static FunctionCallContent Draft(string id, string sourceKey) =>
        Call("SubmitDraft", new { body = "Reply", source_keys = new[] { sourceKey }, category = "other", urgency = "low" }, id);

    private static string Error(JsonElement result) => result.GetProperty("error").GetString()!;

    private static async Task<string> GetDeviceJsonAsync(AgentTestHost host)
    {
        await using var db = PostgresFixture.CreateContext(host.Database);
        var device = await db.Devices.AsNoTracking()
            .SingleAsync(d => d.Serial == AgentTestHost.ResettableSerial, Cancel);
        return JsonSerializer.Serialize(device);
    }
}
