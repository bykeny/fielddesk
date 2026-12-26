using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Agent;
using FieldDesk.Api.Features.Devices;
using Microsoft.EntityFrameworkCore;
using static FieldDesk.Tests.ScriptedChatClient;

namespace FieldDesk.Tests;

/// <summary>Approving and rejecting over HTTP. ProposalDecisionTests covers what a decision does.</summary>
public class ProposalEndpointTests(PostgresFixture postgres)
{
    private static readonly object Escalation = new { reason = "Not covered.", category = "other", urgency = "low" };
    private static readonly object Draft = new
    {
        body = "The reset is done.", source_keys = new[] { "trackpro-x2/manual#e-512-upload-queue-stalled" },
        category = "data_sync", urgency = "normal"
    };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Approve_returns_the_run_with_its_draft_and_what_happened_to_the_device()
    {
        // Without a fake, so the simulated gateway really resets the device.
        var (host, _, proposal) = await AgentTestHost.StartPausedAsync(postgres, null, Reply(Call("SubmitDraft", Draft)));
        await using var hostLifetime = host;
        var before = (await host.GetAsync<AgentRunDetails>($"/agent-runs/{proposal.AgentRunId}")).Proposal!;
        Assert.Equal(
            (AgentTestHost.ResettableSerial, "Truck 9", 2610, ProposedActionStatus.Pending),
            (before.DeviceSerial, before.DeviceLabel, before.UnsentRecords!.Value, before.Status));
        Assert.Equal((null, null, null, null), (before.DecidedBy, before.DecidedAt, before.DecisionNote, before.Result));

        using var response = await host.Client.PostAsJsonAsync(
            $"/proposed-actions/{proposal.Id}/approve",
            // The last one must be ignored, because the name comes from the settings.
            new { customerAcceptedDataLoss = true, note = "Asked by phone.", decidedBy = "Somebody else" }, Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync(Cancel);
        var run = JsonSerializer.Deserialize<AgentRunDetails>(json, ApiFactory.Json)!;
        Assert.Equal((proposal.AgentRunId, AgentRunStatus.Completed, AgentOutcome.Draft), (run.Id, run.Status, run.Outcome!.Value));
        Assert.Equal("The reset is done.", run.Draft!.Body);
        var after = run.Proposal!;
        Assert.Equal(
            (ProposedActionStatus.Succeeded, 0, "Support agent", "Asked by phone.", "Reset done. 2610 unsent records were deleted."),
            (after.Status, after.UnsentRecords!.Value, after.DecidedBy, after.DecisionNote, after.Result));
        Assert.NotNull(after.DecidedAt);
        Assert.Equal(json, await host.Client.GetStringAsync($"/agent-runs/{run.Id}", Cancel));
    }

    [Fact]
    public async Task An_open_proposal_shows_each_rule_with_the_current_value()
    {
        var gateway = new FakeDeviceGateway();
        var (host, _, proposal) = await AgentTestHost.StartPausedAsync(postgres, gateway);
        await using var hostLifetime = host;

        Assert.Equal(
            [
                new ResetRuleResult("The last error is E-512", true, "E-512"),
                new ResetRuleResult("At least 2 syncs have failed", true, "2"),
                new ResetRuleResult("The tracker is active", true, "active"),
                new ResetRuleResult("The tracker is connected to the network", true, "connected"),
                new ResetRuleResult("The tracker runs on main power", true, "main")
            ],
            await GetRulesAsync());

        // The queue recovered by itself, and the tracker stopped reporting its power source.
        await using var db = PostgresFixture.CreateContext(host.Database);
        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE devices SET last_error_code = NULL,
                simulated_status = simulated_status - 'power_source' || jsonb_build_object('failed_syncs', 0)
            WHERE serial = {AgentTestHost.ResettableSerial}
            """, Cancel);

        Assert.Equal(
            [
                new ResetRuleResult("The last error is E-512", false, "none"),
                new ResetRuleResult("At least 2 syncs have failed", false, "0"),
                new ResetRuleResult("The tracker is active", true, "active"),
                new ResetRuleResult("The tracker is connected to the network", true, "connected"),
                new ResetRuleResult("The tracker runs on main power", false, null)
            ],
            await GetRulesAsync());

        // The rules on the screen can be old, so approving checks them again.
        using var response = await host.PostApproveAsync(proposal.Id);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ProposedActionStatus.Failed, (await host.GetProposalsAsync()).Single().Status);
        Assert.Empty(gateway.Calls);
        Assert.Empty(await GetRulesAsync());

        async Task<List<ResetRuleResult>> GetRulesAsync() =>
            (await host.GetAsync<AgentRunDetails>($"/agent-runs/{proposal.AgentRunId}")).Proposal!.Rules;
    }

    [Fact]
    public void The_model_still_reads_the_same_description_of_the_rules() =>
        Assert.Equal(
            "A reset needs all of: last error E-512, at least 2 failed syncs, mode active, network connected, main power.",
            ResetRules.Description);

    [Fact]
    public async Task Reject_returns_the_run_after_it_continued()
    {
        var gateway = new FakeDeviceGateway();
        var (host, _, proposal) = await AgentTestHost.StartPausedAsync(postgres, gateway, Reply(Call("Escalate", Escalation)));
        await using var hostLifetime = host;

        using var response = await host.PostRejectAsync(proposal.Id, "The customer called.");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var run = (await response.Content.ReadFromJsonAsync<AgentRunDetails>(ApiFactory.Json, Cancel))!;
        Assert.Equal((AgentRunStatus.Escalated, "Not covered."), (run.Status, run.EscalationReason));
        Assert.Equal(
            (ProposedActionStatus.Rejected, "The customer called.", 2610, null),
            (run.Proposal!.Status, run.Proposal.DecisionNote, run.Proposal.UnsentRecords!.Value, run.Proposal.Result));
        Assert.Empty(gateway.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_simultaneous_decisions_give_one_200_and_one_409(bool bothApprove)
    {
        var release = new TaskCompletionSource();
        var gateway = new FakeDeviceGateway();
        var (host, chat, proposal) = await AgentTestHost.StartPausedAsync(
            postgres, gateway, Reply(Call("Escalate", Escalation)));
        await using var hostLifetime = host;
        chat.OnRequest = _ => release.Task;

        Task<HttpResponseMessage>[] requests =
            [host.PostApproveAsync(proposal.Id), bothApprove ? host.PostApproveAsync(proposal.Id) : host.PostRejectAsync(proposal.Id)];
        // The winner waits for the model, so the first answer must come from the loser.
        var loser = await await Task.WhenAny(requests).WaitAsync(TimeSpan.FromSeconds(20), Cancel);
        release.SetResult();
        var responses = await Task.WhenAll(requests);

        Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        var status = (await host.GetProposalsAsync()).Single().Status;
        Assert.Equal(status == ProposedActionStatus.Succeeded ? 1 : 0, gateway.Calls.Count);
        Assert.True(status == ProposedActionStatus.Succeeded || (!bothApprove && status == ProposedActionStatus.Rejected));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_expired_proposal_gives_409_and_escalates(bool approve)
    {
        var gateway = new FakeDeviceGateway();
        var (host, _, proposal) = await AgentTestHost.StartPausedAsync(postgres, gateway);
        await using var hostLifetime = host;
        await using var db = PostgresFixture.CreateContext(host.Database);
        await db.ProposedActions.ExecuteUpdateAsync(
            s => s.SetProperty(a => a.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)), Cancel);

        using var response = await (approve ? host.PostApproveAsync(proposal.Id) : host.PostRejectAsync(proposal.Id));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("expired", await response.Content.ReadAsStringAsync(Cancel));
        var run = await host.GetAsync<AgentRunDetails>($"/agent-runs/{proposal.AgentRunId}");
        Assert.Equal((AgentRunStatus.Escalated, ProposedActionStatus.Expired), (run.Status, run.Proposal!.Status));
        Assert.Empty(gateway.Calls);
    }

    [Fact]
    public async Task An_approval_finishes_when_the_client_disconnects_during_the_reset()
    {
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var tokenWasCancelled = false;
        var gateway = new FakeDeviceGateway
        {
            OnReset = async token =>
            {
                started.SetResult();
                await release.Task;
                tokenWasCancelled = token.IsCancellationRequested;
                return new ResetResult(ResetOutcome.Succeeded);
            }
        };
        var (host, _, proposal) = await AgentTestHost.StartPausedAsync(postgres, gateway, Reply(Call("SubmitDraft", Draft)));
        await using var hostLifetime = host;
        using var disconnect = CancellationTokenSource.CreateLinkedTokenSource(Cancel);

        var request = host.PostApproveAsync(proposal.Id, disconnect.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(20), Cancel);
        await disconnect.CancelAsync();
        // Release the gateway first: the test server ends the cancelled request only when its handler is done.
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(20), Cancel));

        await using var db = PostgresFixture.CreateContext(host.Database);
        var saved = await LoadAsync();
        for (var i = 0; i < 100 && saved.AgentRun.Status != AgentRunStatus.Completed; i++)
        {
            await Task.Delay(100, Cancel);
            saved = await LoadAsync();
        }

        Assert.False(tokenWasCancelled);
        Assert.Equal(
            (ProposedActionStatus.Succeeded, AgentRunStatus.Completed, TicketStatus.DraftReady),
            (saved.Status, saved.AgentRun.Status, saved.AgentRun.Ticket.Status));
        Assert.Single(gateway.Calls);

        Task<ProposedAction> LoadAsync() =>
            db.ProposedActions.AsNoTracking().Include(a => a.AgentRun.Ticket).SingleAsync(Cancel);
    }

    [Fact]
    public async Task Invalid_requests_are_refused_and_change_nothing()
    {
        var gateway = new FakeDeviceGateway();
        var (host, chat, proposal) = await AgentTestHost.StartPausedAsync(postgres, gateway);
        await using var hostLifetime = host;
        var before = await GetRowsAsync(host);
        var tooLong = new string('x', 1001);
        (string Action, string Body)[] invalid =
        [
            ("approve", "{}"),
            ("approve", """{"note":"No consent."}"""),
            ("approve", """{"customerAcceptedDataLoss":false}"""),
            ("approve", """{"customerAcceptedDataLoss":null}"""),
            ("approve", """{"customerAcceptedDataLoss":"true"}"""),
            ("approve", $$"""{"customerAcceptedDataLoss":true,"note":"{{tooLong}}"}"""),
            ("approve", """{"customerAcceptedDataLoss":true,"note":"a\u0000b"}"""),
            ("approve", ""),
            ("reject", "{}"),
            ("reject", """{"note":null}"""),
            ("reject", """{"note":""}"""),
            ("reject", """{"note":"  "}"""),
            ("reject", $$"""{"note":"{{tooLong}}"}"""),
            ("reject", """{"note":"a\u0000b"}"""),
            ("reject", "")
        ];

        foreach (var (action, body) in invalid)
        {
            using var response = await PostAsync(host, proposal.Id, action, body);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{action} {body}: {response.StatusCode}");
        }

        Assert.Equal(HttpStatusCode.NotFound, (await host.PostApproveAsync(Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.PostRejectAsync(Guid.NewGuid())).StatusCode);

        await using (var withoutKey = AgentTestHost.Restart(host, chat: null, gateway))
        {
            foreach (var response in new[]
                { await withoutKey.PostApproveAsync(proposal.Id), await withoutKey.PostRejectAsync(proposal.Id) })
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                Assert.Contains("Gemini API key", await response.Content.ReadAsStringAsync(Cancel));
            }
        }

        Assert.Equal(before, await GetRowsAsync(host));
        Assert.Empty(gateway.Calls);
        Assert.Equal(2, chat.Requests.Count);
    }

    [Fact]
    public async Task A_note_of_1000_characters_is_accepted()
    {
        var note = new string('x', 1000);
        var (host, _, proposal) = await AgentTestHost.StartPausedAsync(
            postgres, new FakeDeviceGateway(), Reply(Call("Escalate", Escalation)));
        await using var hostLifetime = host;

        Assert.Equal(HttpStatusCode.OK, (await host.PostRejectAsync(proposal.Id, note)).StatusCode);

        Assert.Equal(note, (await host.GetProposalsAsync()).Single().DecisionNote);
    }

    private static async Task<HttpResponseMessage> PostAsync(AgentTestHost host, Guid id, string action, string body)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        return await host.Client.PostAsync($"/proposed-actions/{id}/{action}", content, Cancel);
    }

    /// <summary>Everything that a decision can change.</summary>
    private static async Task<string> GetRowsAsync(AgentTestHost host)
    {
        await using var db = PostgresFixture.CreateContext(host.Database);
        return JsonSerializer.Serialize(new
        {
            Proposals = await db.ProposedActions.AsNoTracking().ToListAsync(Cancel),
            Runs = await db.AgentRuns.AsNoTracking().ToListAsync(Cancel),
            Tickets = await db.Tickets.AsNoTracking().OrderBy(t => t.Id).ToListAsync(Cancel),
            Devices = await db.Devices.AsNoTracking().OrderBy(d => d.Id).ToListAsync(Cancel)
        });
    }
}
