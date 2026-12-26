using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Agent;
using FieldDesk.Api.Features.Tickets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using static FieldDesk.Tests.ScriptedChatClient;

namespace FieldDesk.Tests;

/// <summary>What the endpoints return, simultaneous requests, and startup recovery.</summary>
public class AgentEndpointTests(PostgresFixture postgres)
{
    private const string SimKey = "trackpro-x2/manual#e-204-sim-not-detected";
    private static readonly object Escalation = new { reason = "Not covered.", category = "other", urgency = "low" };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_run_is_returned_with_its_tool_calls_and_draft_but_without_the_history()
    {
        var chat = new ScriptedChatClient(
            Reply(Call("SearchManuals", new { query = "E-204" }), new TextReasoningContent(null) { ProtectedData = "c2VjcmV0" }),
            Reply(Call("SubmitDraft", new
            {
                body = "Too early.", source_keys = new[] { "invented" }, category = "connectivity", urgency = "low"
            })),
            Reply(Call("SubmitDraft", new
            {
                body = "Reseat the SIM.", source_keys = new[] { SimKey }, category = "connectivity", urgency = "normal"
            })));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);

        using var response = await host.PostRunAsync();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync(Cancel);
        var run = JsonSerializer.Deserialize<AgentRunDetails>(json, ApiFactory.Json)!;
        Assert.Equal($"/agent-runs/{run.Id}", response.Headers.Location!.ToString());
        Assert.Equal(
            (host.TicketId, AgentRunStatus.Completed, AgentOutcome.Draft, "connectivity", "normal", 3, 300, 75),
            (run.TicketId, run.Status, run.Outcome!.Value, run.Category, run.Urgency, run.Steps, run.InputTokens,
                run.OutputTokens));
        Assert.Equal(["SearchManuals", "SubmitDraft", "SubmitDraft"], run.ToolCalls.Select(c => c.Name));
        Assert.Equal("E-204", run.ToolCalls[0].Arguments!["query"]!.ToString());
        Assert.Contains("invented", run.ToolCalls[1].Error);
        Assert.Null(run.ToolCalls[0].Error);
        Assert.Null(run.ToolCalls[2].Error);
        Assert.Equal("Reseat the SIM.", run.Draft!.Body);
        var citation = Assert.Single(run.Draft.Citations);
        Assert.Equal(SimKey, citation.SourceKey);
        Assert.Contains("nano-SIM", citation.QuotedText);
        Assert.Null(run.Proposal);
        Assert.DoesNotContain("c2VjcmV0", json);
        Assert.DoesNotContain("You are a support agent", json);

        Assert.Equal(json, await host.Client.GetStringAsync($"/agent-runs/{run.Id}", Cancel));
        var ticket = await host.GetAsync<TicketDetails>($"/tickets/{host.TicketId}");
        Assert.Equal([0, 1], ticket.Messages.Select(m => m.Citations.Count));
        Assert.Equal(citation, ticket.Messages[1].Citations[0]);
    }

    [Fact]
    public async Task A_paused_run_returns_its_proposal()
    {
        var chat = new ScriptedChatClient(
            Reply(Call("GetDeviceStatus")),
            Reply(Call("ResetDevice", new { reason = "All met.", category = "data_sync", urgency = "high" })));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.ResettableSerial);

        var run = await host.GetAsync<AgentRunDetails>($"/agent-runs/{(await host.RunAsync()).Id}");

        Assert.Equal((AgentRunStatus.AwaitingApproval, null), (run.Status, run.Draft));
        Assert.Equal(
            ("ResetDevice", "All met.", ProposedActionStatus.Pending),
            (run.Proposal!.ToolName, run.Proposal.Reason, run.Proposal.Status));
    }

    [Fact]
    public async Task A_run_never_shows_the_category_and_urgency_of_another_run()
    {
        var chat = new ScriptedChatClient(
            Fail(new HttpRequestException("No connection")), Reply(Call("Escalate", Escalation)));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);

        var failedId = (await host.RunAsync()).Id;
        var secondId = (await host.RunAsync()).Id;

        var failed = await host.GetAsync<AgentRunDetails>($"/agent-runs/{failedId}");
        Assert.Equal((AgentRunStatus.Failed, null, null), (failed.Status, failed.Category, failed.Urgency));
        var second = await host.GetAsync<AgentRunDetails>($"/agent-runs/{secondId}");
        Assert.Equal(("other", "low"), (second.Category, second.Urgency));
    }

    [Fact]
    public async Task A_repeated_call_ID_does_not_mix_up_the_results()
    {
        var chat = new ScriptedChatClient(
            Reply(Call("Escalate", new { reason = "", category = "other", urgency = "low" }, "call-1")),
            Reply(Call("Escalate", Escalation, "call-1")));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);

        var run = await host.GetAsync<AgentRunDetails>($"/agent-runs/{(await host.RunAsync()).Id}");

        Assert.Equal([true, false], run.ToolCalls.Select(c => c.Error is not null));
    }

    [Fact]
    public async Task An_unknown_run_returns_404()
    {
        await using var host = await AgentTestHost.StartAsync(postgres, chat: null, serial: null);

        using var response = await host.Client.GetAsync($"/agent-runs/{Guid.NewGuid()}", Cancel);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Two_simultaneous_requests_give_one_201_and_one_409()
    {
        var release = new TaskCompletionSource();
        var chat = new ScriptedChatClient(Reply(Call("Escalate", Escalation))) { OnRequest = _ => release.Task };
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);

        Task<HttpResponseMessage>[] requests = [host.PostRunAsync(), host.PostRunAsync()];
        // The winner waits for the model, so the first answer must come from the loser.
        var loser = await await Task.WhenAny(requests).WaitAsync(TimeSpan.FromSeconds(30), Cancel);
        release.SetResult();
        var responses = await Task.WhenAll(requests);

        Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
        Assert.Equal(
            [HttpStatusCode.Created, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        await using var db = PostgresFixture.CreateContext(host.Database);
        Assert.Equal(1, await db.AgentRuns.CountAsync(Cancel));
    }

    [Fact]
    public async Task A_run_finishes_when_the_client_disconnects()
    {
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var chat = new ScriptedChatClient(Reply(Call("GetDeviceStatus")), Reply(Call("Escalate", Escalation)));
        chat.OnRequest = _ =>
        {
            started.TrySetResult();
            return release.Task;
        };
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.OtherSerial);
        using var disconnect = CancellationTokenSource.CreateLinkedTokenSource(Cancel);

        var request = host.Client.PostAsync($"/tickets/{host.TicketId}/agent-runs", null, disconnect.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
        await disconnect.CancelAsync();
        // Release the model first: the test server ends the cancelled request only when its handler is done.
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => request.WaitAsync(TimeSpan.FromSeconds(30), Cancel));

        await using var db = PostgresFixture.CreateContext(host.Database);
        var run = await db.AgentRuns.AsNoTracking().SingleAsync(Cancel);
        for (var i = 0; i < 100 && run.Status == AgentRunStatus.Running; i++)
        {
            await Task.Delay(100, Cancel);
            run = await db.AgentRuns.AsNoTracking().SingleAsync(Cancel);
        }

        Assert.Equal((AgentRunStatus.Escalated, 2, null), (run.Status, run.StepCount, run.Error));
    }

    [Fact]
    public async Task Startup_frees_interrupted_runs_and_leaves_the_others_alone()
    {
        var database = postgres.NewDatabase();
        await PostgresFixture.SeedAsync(database);
        await using var db = PostgresFixture.CreateContext(database);
        var tickets = await db.Tickets.OrderBy(t => t.Id).Take(3).ToListAsync(Cancel);
        (AgentRunStatus Run, TicketStatus Ticket)[] before =
        [
            (AgentRunStatus.Running, TicketStatus.Processing),
            (AgentRunStatus.AwaitingApproval, TicketStatus.AwaitingApproval),
            (AgentRunStatus.Completed, TicketStatus.DraftReady)
        ];
        foreach (var (ticket, status) in tickets.Zip(before))
        {
            ticket.Status = status.Ticket;
            db.AgentRuns.Add(new AgentRun { Ticket = ticket, Status = status.Run, Model = "test", PromptVersion = "1" });
        }

        await db.SaveChangesAsync(Cancel);

        await using var api = new ApiFactory(database);
        using var client = api.CreateClient();

        db.ChangeTracker.Clear();
        var runs = await db.AgentRuns.Include(r => r.Ticket).OrderBy(r => r.TicketId).ToListAsync(Cancel);
        Assert.Equal(
            [(AgentRunStatus.Failed, TicketStatus.New), before[1], before[2]],
            runs.Select(r => (r.Status, r.Ticket.Status)));
        Assert.Contains("stopped", runs[0].Error);
        Assert.NotNull(runs[0].FinishedAt);
        Assert.All(runs.Skip(1), r => Assert.Null(r.Error));
    }
}
