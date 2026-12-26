using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Agent;
using FieldDesk.Api.Features.Devices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using static FieldDesk.Tests.ScriptedChatClient;

namespace FieldDesk.Tests;

/// <summary>Approving and rejecting a reset, and how the run continues.</summary>
public class ProposalDecisionTests(PostgresFixture postgres)
{
    private const string ResetKey = "trackpro-x2/manual#e-512-upload-queue-stalled";
    private static readonly object Reset = new { reason = "All met.", category = "data_sync", urgency = "high" };
    private static readonly object Escalation = new { reason = "Not covered.", category = "other", urgency = "low" };
    private static readonly object Draft = new
    {
        body = "The reset is done.", source_keys = new[] { ResetKey }, category = "data_sync", urgency = "normal"
    };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Approve_resets_once_with_the_ID_of_the_proposal_and_ends_with_a_draft()
    {
        var gateway = new FakeDeviceGateway();
        var (host, chat, proposal) = await PauseAsync(gateway, Reply(Call("SubmitDraft", Draft)));
        await using var _ = host;
        var statusesDuringReset = new List<(ProposedActionStatus, AgentRunStatus, TicketStatus)>();
        gateway.OnReset = async _ =>
        {
            statusesDuringReset.Add(await GetStatusesAsync(host));
            return new ResetResult(ResetOutcome.Succeeded);
        };
        chat.OnRequest = async _ => statusesDuringReset.Add(await GetStatusesAsync(host));

        var decision = await host.ApproveAsync(proposal.Id, "Asked by phone.");

        Assert.Null(decision.Refusal);
        Assert.Equal((AgentRunStatus.Completed, AgentOutcome.Draft), (decision.Run!.Status, decision.Run.Outcome!.Value));
        Assert.Equal((proposal.DeviceId, proposal.Id), Assert.Single(gateway.Calls));
        Assert.Equal(
            [
                (ProposedActionStatus.Executing, AgentRunStatus.AwaitingApproval, TicketStatus.AwaitingApproval),
                (ProposedActionStatus.Succeeded, AgentRunStatus.Running, TicketStatus.Processing)
            ], statusesDuringReset);
        var result = Assert.Single(chat.LastResults().Values.Single().EnumerateObject());
        Assert.Equal(("status", "reset_done"), (result.Name, result.Value.GetString()));
        Assert.Equal(
            (ProposedActionStatus.Succeeded, AgentRunStatus.Completed, TicketStatus.DraftReady), await GetStatusesAsync(host));
        var saved = Assert.Single(await host.GetProposalsAsync());
        Assert.Equal(
            ("Support agent", "Asked by phone.", "Reset done. 2610 unsent records were deleted."),
            (saved.DecidedBy, saved.DecisionNote, saved.Result));
        Assert.NotNull(saved.DecidedAt);
        Assert.Equal("The reset is done.", Assert.Single(await host.GetAiMessagesAsync()).Body);
    }

    [Fact]
    public async Task Approve_with_the_simulated_gateway_resets_the_device_and_the_model_can_see_it()
    {
        var (host, chat, proposal) = await PauseAsync(
            gateway: null, Reply(Call("GetDeviceStatus")), Reply(Call("SubmitDraft", Draft)));
        await using var _ = host;

        await host.ApproveAsync(proposal.Id);

        var status = chat.LastResults().Values.Single();
        Assert.Equal(JsonValueKind.Null, status.GetProperty("last_error_code").ValueKind);
        Assert.Equal(0, status.GetProperty("status").GetProperty("unsent_records").GetInt32());
        Assert.Equal("Reset done. 2610 unsent records were deleted.", (await host.GetProposalsAsync()).Single().Result);
    }

    [Fact]
    public async Task Of_two_approvals_at_the_same_time_only_one_resets()
    {
        var release = new TaskCompletionSource();
        var gateway = new FakeDeviceGateway
        {
            OnReset = async _ =>
            {
                await release.Task;
                return new ResetResult(ResetOutcome.Succeeded);
            }
        };
        var (host, chat, proposal) = await PauseAsync(gateway, Reply(Call("SubmitDraft", Draft)));
        await using var _ = host;

        Task<DecisionResult>[] approvals = [host.ApproveAsync(proposal.Id), host.ApproveAsync(proposal.Id)];
        // The winner waits in the gateway, so the first answer must come from the loser.
        var loser = await await Task.WhenAny(approvals).WaitAsync(TimeSpan.FromSeconds(20), Cancel);
        release.SetResult();
        var results = await Task.WhenAll(approvals);

        Assert.Contains("Executing", loser.Refusal);
        Assert.Single(results, r => r.Run?.Status == AgentRunStatus.Completed);
        Assert.Single(gateway.Calls);
        Assert.Equal(3, chat.Requests.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_approval_and_a_rejection_never_both_count(bool approveFirst)
    {
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var gateway = new FakeDeviceGateway();
        var (host, chat, proposal) = await PauseAsync(gateway, Reply(Call("Escalate", Escalation)));
        await using var _ = host;
        chat.OnRequest = _ =>
        {
            started.TrySetResult();
            return release.Task;
        };

        // The first decision is saved and its run is waiting for the model when the second one arrives.
        var first = approveFirst ? host.ApproveAsync(proposal.Id) : host.RejectAsync(proposal.Id);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(20), Cancel);
        var second = await (approveFirst ? host.RejectAsync(proposal.Id) : host.ApproveAsync(proposal.Id));
        release.SetResult();

        Assert.NotNull(second.Refusal);
        Assert.Equal(AgentRunStatus.Escalated, (await first).Run!.Status);
        Assert.Equal(approveFirst ? 1 : 0, gateway.Calls.Count);
        Assert.Equal(
            approveFirst ? ProposedActionStatus.Succeeded : ProposedActionStatus.Rejected,
            (await host.GetProposalsAsync()).Single().Status);
    }

    [Fact]
    public async Task Two_tickets_for_the_same_device_cannot_both_reset_it()
    {
        var (host, _, first) = await PauseAsync(
            gateway: null, Reply(Call("GetDeviceStatus")), Reply(Call("ResetDevice", Reset)), Reply(Call("Escalate", Escalation)));
        await using var hostLifetime = host;
        await using var db = PostgresFixture.CreateContext(host.Database);
        var second = await AddProposalForSameDeviceAsync(host, first);

        // While the first is Executing, the second cannot even start.
        await db.ProposedActions.Where(a => a.Id == first.Id).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.Status, ProposedActionStatus.Executing)
            .SetProperty(a => a.DecidedBy, "x").SetProperty(a => a.DecidedAt, DateTimeOffset.UtcNow), Cancel);
        Assert.Contains("Another reset", (await host.ApproveAsync(second.Id)).Refusal);
        await db.ProposedActions.Where(a => a.Id == first.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, ProposedActionStatus.Pending), Cancel);

        // At the same time: the loser is either refused, or finds that the device no longer meets the rules.
        await Task.WhenAll(host.ApproveAsync(first.Id), host.ApproveAsync(second.Id));

        var proposals = await host.GetProposalsAsync();
        Assert.Single(proposals, p => p.Status == ProposedActionStatus.Succeeded);
        Assert.Single(proposals, p => p.Status is ProposedActionStatus.Pending or ProposedActionStatus.Failed);
        var device = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == first.DeviceId, Cancel);
        Assert.Single(JsonNode.Parse(device.SimulatedStatus)!["reset_keys"]!.AsArray());
    }

    [Fact]
    public async Task An_unknown_reset_blocks_approvals_for_the_same_device_but_not_rejections()
    {
        // The fake gateway does not change the device, so the rules alone would allow the second reset.
        var gateway = new FakeDeviceGateway { OnReset = _ => throw new TimeoutException() };
        var (host, _, first) = await PauseAsync(
            gateway, Reply(Call("GetDeviceStatus")), Reply(Call("ResetDevice", Reset)), Reply(Call("Escalate", Escalation)));
        await using var hostLifetime = host;
        var second = await AddProposalForSameDeviceAsync(host, first);
        await host.ApproveAsync(first.Id);

        var approval = await host.ApproveAsync(second.Id);

        Assert.Single(gateway.Calls);
        Assert.Null(approval.Run);
        Assert.Contains("may have happened. Check the device first", approval.Refusal);
        var statuses = (await host.GetProposalsAsync()).ToDictionary(p => p.Id, p => p.Status);
        Assert.Equal(
            (ProposedActionStatus.Unknown, ProposedActionStatus.Pending), (statuses[first.Id], statuses[second.Id]));

        var rejection = await host.RejectAsync(second.Id);

        Assert.Equal("Not covered.", rejection.Run!.EscalationReason);
        Assert.Single(gateway.Calls);
    }

    [Fact]
    public async Task Approving_works_again_25_hours_after_the_unknown_reset()
    {
        var gateway = new FakeDeviceGateway { OnReset = _ => throw new TimeoutException() };
        var (host, _, first) = await PauseAsync(
            gateway, Reply(Call("GetDeviceStatus")), Reply(Call("ResetDevice", Reset)), Reply(Call("Escalate", Escalation)));
        await using var hostLifetime = host;
        var second = await AddProposalForSameDeviceAsync(host, first);
        await host.ApproveAsync(first.Id);
        gateway.OnReset = _ => Task.FromResult(new ResetResult(ResetOutcome.Succeeded));

        await SetDecidedAtAsync(DateTimeOffset.UtcNow.AddHours(-25).AddMinutes(1));
        Assert.NotNull((await host.ApproveAsync(second.Id)).Refusal);
        await SetDecidedAtAsync(DateTimeOffset.UtcNow.AddHours(-25).AddMinutes(-1));
        Assert.Null((await host.ApproveAsync(second.Id)).Refusal);

        Assert.Equal([first.Id, second.Id], gateway.Calls.Select(c => c.Key));

        async Task SetDecidedAtAsync(DateTimeOffset time)
        {
            await using var db = PostgresFixture.CreateContext(host.Database);
            await db.ProposedActions.Where(a => a.Id == first.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.DecidedAt, time), Cancel);
        }
    }

    [Fact]
    public async Task Reject_never_calls_the_gateway_and_gives_the_model_the_note()
    {
        const string note = "Kunde möchte \"warten\".";
        var gateway = new FakeDeviceGateway();
        var (host, chat, proposal) = await PauseAsync(gateway, Reply(Call("Escalate", Escalation)));
        await using var _ = host;
        var before = await GetDeviceJsonAsync(host);
        var statuses = new List<(ProposedActionStatus, AgentRunStatus, TicketStatus)>();
        chat.OnRequest = async _ => statuses.Add(await GetStatusesAsync(host));

        var decision = await host.RejectAsync(proposal.Id, note);

        Assert.Equal(AgentRunStatus.Escalated, decision.Run!.Status);
        Assert.Empty(gateway.Calls);
        Assert.Equal(before, await GetDeviceJsonAsync(host));
        Assert.Equal([(ProposedActionStatus.Rejected, AgentRunStatus.Running, TicketStatus.Processing)], statuses);
        var result = chat.LastResults().Values.Single();
        Assert.Equal(("rejected", note), (result.GetProperty("status").GetString(), result.GetProperty("note").GetString()));
        var saved = (await host.GetProposalsAsync()).Single();
        Assert.Equal(
            (ProposedActionStatus.Rejected, "Support agent", note, null),
            (saved.Status, saved.DecidedBy, saved.DecisionNote, saved.Result));
        Assert.NotNull(saved.DecidedAt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_the_result_of_the_proposed_reset_changes_in_the_history(bool approve)
    {
        // Bytes that give a "+" and a "/" in base64, which are easy to damage.
        var signature = Convert.ToBase64String([0xFB, 0xEF, 0xFF, 0x00, 0x10, 0x83]);
        // The first call is refused and uses the same ID as the accepted one, so only the position tells them apart.
        // The accepted one stands between two refused calls.
        var chat = new ScriptedChatClient(
            Reply(Call("ResetDevice", Reset, "call-1"), new TextReasoningContent("Hm.") { ProtectedData = signature }),
            Reply(Call("GetDeviceStatus", id: "call-2"), new TextReasoningContent(null) { ProtectedData = signature }),
            Reply(
                new TextContent("I propose a reset."),
                Call("Escalate", Escalation, "call-1"), new TextReasoningContent(null) { ProtectedData = signature },
                Call("ResetDevice", Reset, "call-1"),
                Call("ResetDevice", Reset, "call-3")),
            Reply(Call("Escalate", Escalation)));
        await using var host = await AgentTestHost.StartAsync(
            postgres, chat, AgentTestHost.ResettableSerial, gateway: new FakeDeviceGateway());
        var paused = (await host.RunAsync()).ChatHistory;
        var proposal = (await host.GetProposalsAsync()).Single();
        string? continued = null;
        chat.OnRequest = async _ =>
        {
            await using var db = PostgresFixture.CreateContext(host.Database);
            continued = await db.AgentRuns.Select(r => r.ChatHistory).SingleAsync(Cancel);
        };

        await (approve ? host.ApproveAsync(proposal.Id) : host.RejectAsync(proposal.Id, "No."));

        var expected = JsonNode.Parse(paused)!;
        var results = expected.AsArray()[^1]!["contents"]!.AsArray();
        Assert.Equal(3, results.Count);
        Assert.Equal("waiting_for_approval", (string)results[1]!["result"]!["status"]!);
        results[1]!["result"] = JsonNode.Parse(approve ? """{"status":"reset_done"}""" : """{"status":"rejected","note":"No."}""");
        // As text, so the order of the keys counts too.
        Assert.Equal(expected.ToJsonString(), JsonNode.Parse(continued!)!.ToJsonString());
        var sent = chat.Requests[3].Messages.SelectMany(m => m.Contents).OfType<TextReasoningContent>().ToList();
        Assert.Equal(3, sent.Count);
        Assert.All(sent, c => Assert.Equal(signature, c.ProtectedData));
    }

    [Theory]
    [InlineData("last_error_code = NULL")]
    [InlineData("simulated_status = jsonb_set(simulated_status, '{network}', '\"offline\"')")]
    public async Task A_device_that_no_longer_meets_the_rules_is_not_reset(string change)
    {
        var gateway = new FakeDeviceGateway();
        var (host, chat, proposal) = await PauseAsync(gateway);
        await using var _ = host;
        await using (var db = PostgresFixture.CreateContext(host.Database))
        {
            var sql = $"UPDATE devices SET {change} WHERE id = '{proposal.DeviceId}'";
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(sql.Replace("{", "{{").Replace("}", "}}"), Cancel));
        }

        var decision = await host.ApproveAsync(proposal.Id);

        Assert.Empty(gateway.Calls);
        await AssertEscalatedWithoutModelAsync(host, chat, ProposedActionStatus.Failed, "was not reset");
        Assert.Contains("no longer meets the rules", decision.Run!.EscalationReason);
    }

    public static TheoryData<string, Func<CancellationToken, Task<ResetResult>>, ProposedActionStatus, string> BadResets => new()
    {
        { "failure", _ => Task.FromResult(new ResetResult(ResetOutcome.Failed, "Refused.")), ProposedActionStatus.Failed, "was not reset" },
        { "unknown", _ => Task.FromResult(new ResetResult(ResetOutcome.Unknown)), ProposedActionStatus.Unknown, "may have been reset" },
        { "error", _ => throw new InvalidOperationException("private detail"), ProposedActionStatus.Unknown, "may have been reset" },
        { "timeout", token => Task.Delay(-1, token).ContinueWith<ResetResult>(_ => throw new TaskCanceledException()),
            ProposedActionStatus.Unknown, "may have been reset" },
        { "ignores the time limit", _ => new TaskCompletionSource<ResetResult>().Task,
            ProposedActionStatus.Unknown, "may have been reset" }
    };

    [Theory]
    [MemberData(nameof(BadResets), DisableDiscoveryEnumeration = true)]
    public async Task A_reset_without_success_escalates_and_is_never_repeated(
        string name, Func<CancellationToken, Task<ResetResult>> onReset, ProposedActionStatus status, string reason)
    {
        Assert.NotEmpty(name);
        var gateway = new FakeDeviceGateway { OnReset = onReset };
        var (host, chat, proposal) = await PauseAsync(gateway);
        await using var _ = host;

        var decision = await host.DecideAsync((decisions, client) =>
        {
            decisions.GatewayTimeLimit = TimeSpan.FromMilliseconds(200);
            return decisions.ApproveAsync(proposal.Id, null, client);
        });

        Assert.DoesNotContain("private detail", decision.Run!.EscalationReason);
        Assert.NotNull((await host.ApproveAsync(proposal.Id)).Refusal);
        await using (var restarted = new ApiFactory(host.Database, gateway: gateway))
        {
            restarted.CreateClient().Dispose();
        }

        Assert.Single(gateway.Calls);
        await AssertEscalatedWithoutModelAsync(host, chat, status, reason);
    }

    [Theory]
    [InlineData(true, "The device was reset")]
    [InlineData(false, "The device was not reset")]
    public async Task When_the_model_fails_after_a_decision_the_ticket_is_escalated_and_not_New(bool approve, string reason)
    {
        var (host, chat, proposal) = await PauseAsync(
            new FakeDeviceGateway(), Fail(new HttpRequestException("No connection")));
        await using var _ = host;

        var run = (await (approve ? host.ApproveAsync(proposal.Id) : host.RejectAsync(proposal.Id))).Run!;

        // The ticket first, because New would allow a run that proposes the same reset again.
        Assert.Equal(TicketStatus.Escalated, (await GetStatusesAsync(host)).Ticket);
        Assert.Equal((AgentRunStatus.Escalated, AgentOutcome.Escalate), (run.Status, run.Outcome!.Value));
        Assert.Contains("No connection", run.Error);
        Assert.Contains(reason, run.EscalationReason);
        Assert.NotNull(run.FinishedAt);
        Assert.Equal(HttpStatusCode.Conflict, (await host.PostRunAsync()).StatusCode);
        Assert.Equal(3, chat.Requests.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_expired_proposal_cannot_be_decided_and_escalates(bool approve)
    {
        var gateway = new FakeDeviceGateway();
        var (host, chat, proposal) = await PauseAsync(gateway);
        await using var _ = host;
        await using (var db = PostgresFixture.CreateContext(host.Database))
        {
            await db.ProposedActions.ExecuteUpdateAsync(
                s => s.SetProperty(a => a.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)), Cancel);
        }

        var decision = await (approve ? host.ApproveAsync(proposal.Id) : host.RejectAsync(proposal.Id));

        Assert.Null(decision.Run);
        Assert.Contains("expired", decision.Refusal);
        Assert.Empty(gateway.Calls);
        await AssertEscalatedWithoutModelAsync(host, chat, ProposedActionStatus.Expired, "was not reset");
        Assert.Null((await host.GetProposalsAsync()).Single().DecidedBy);
    }

    [Fact]
    public async Task A_proposal_in_the_last_step_can_continue_and_still_stops_at_the_new_limit()
    {
        var status = Reply(Call("GetDeviceStatus"));
        var chat = new ScriptedChatClient(
            [.. Enumerable.Repeat(status, 7), Reply(Call("ResetDevice", Reset)), .. Enumerable.Repeat(status, 5)]);
        await using var host = await AgentTestHost.StartAsync(
            postgres, chat, AgentTestHost.ResettableSerial, gateway: new FakeDeviceGateway());
        var paused = await host.RunAsync();
        Assert.Equal((AgentRunStatus.AwaitingApproval, 8), (paused.Status, paused.StepCount));

        var ended = (await host.ApproveAsync((await host.GetProposalsAsync()).Single().Id)).Run!;

        Assert.Equal((AgentRunStatus.Escalated, 12, null), (ended.Status, ended.StepCount, ended.Error));
        Assert.Equal(12, chat.Requests.Count);
        Assert.Contains("4 steps after the decision. The device was reset", ended.EscalationReason);
        Assert.Equal(TicketStatus.Escalated, (await GetStatusesAsync(host)).Ticket);
    }

    [Fact]
    public async Task After_a_decision_ResetDevice_is_not_offered_and_is_refused()
    {
        // The device still meets the rules, because the fake gateway does not change it.
        var (host, chat, proposal) = await PauseAsync(
            new FakeDeviceGateway(), Reply(Call("GetDeviceStatus")), Reply(Call("ResetDevice", Reset)),
            Reply(Call("SubmitDraft", Draft)));
        await using var _ = host;

        var run = (await host.ApproveAsync(proposal.Id)).Run!;

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Contains("ResetDevice", chat.Requests[1].Options.Tools!.Select(t => t.Name));
        Assert.All(chat.Requests.Skip(2), r => Assert.Equal(
            ["GetDeviceStatus", "SearchManuals", "SubmitDraft", "AskCustomer", "Escalate"], r.Options.Tools!.Select(t => t.Name)));
        Assert.Contains("not available", chat.LastResults().Values.Single().GetProperty("error").GetString());
        Assert.Single(await host.GetProposalsAsync());
    }

    private Task<(AgentTestHost Host, ScriptedChatClient Chat, ProposedAction Proposal)> PauseAsync(
        IDeviceGateway? gateway, params Func<ChatResponse>[] script) =>
        AgentTestHost.StartPausedAsync(postgres, gateway, script);

    /// <summary>A second ticket whose run also waits for approval. Uses the next two responses of the script.</summary>
    private static async Task<ProposedAction> AddProposalForSameDeviceAsync(AgentTestHost host, ProposedAction first)
    {
        await using var db = PostgresFixture.CreateContext(host.Database);
        var otherTicket = new Ticket
        {
            Subject = "Again", CustomerEmail = AgentTestHost.CustomerEmail, DeviceId = first.DeviceId,
            DeviceModelId = await db.Devices.Where(d => d.Id == first.DeviceId).Select(d => d.DeviceModelId).SingleAsync(Cancel),
            Messages = { new TicketMessage { Author = MessageAuthor.Customer, Status = MessageStatus.Received, Body = "E-512" } }
        };
        db.Tickets.Add(otherTicket);
        await db.SaveChangesAsync(Cancel);
        (await host.PostRunAsync(otherTicket.Id)).EnsureSuccessStatusCode();
        return (await host.GetProposalsAsync()).Single(p => p.Id != first.Id);
    }

    private static async Task AssertEscalatedWithoutModelAsync(
        AgentTestHost host, ScriptedChatClient chat, ProposedActionStatus status, string reason)
    {
        Assert.Equal((status, AgentRunStatus.Escalated, TicketStatus.Escalated), await GetStatusesAsync(host));
        await using var db = PostgresFixture.CreateContext(host.Database);
        var run = await db.AgentRuns.SingleAsync(Cancel);
        Assert.Equal((AgentOutcome.Escalate, null), (run.Outcome!.Value, run.Error));
        Assert.Contains(reason, run.EscalationReason);
        Assert.NotNull(run.FinishedAt);
        // Only the two calls before the decision.
        Assert.Equal(2, chat.Requests.Count);
    }

    private static async Task<(ProposedActionStatus Proposal, AgentRunStatus Run, TicketStatus Ticket)> GetStatusesAsync(
        AgentTestHost host)
    {
        await using var db = PostgresFixture.CreateContext(host.Database);
        var row = await db.ProposedActions.Select(a => new { a.Status, Run = a.AgentRun.Status, Ticket = a.AgentRun.Ticket.Status })
            .SingleAsync(Cancel);
        return (row.Status, row.Run, row.Ticket);
    }

    private static async Task<string> GetDeviceJsonAsync(AgentTestHost host)
    {
        await using var db = PostgresFixture.CreateContext(host.Database);
        return JsonSerializer.Serialize(
            await db.Devices.AsNoTracking().SingleAsync(d => d.Serial == AgentTestHost.ResettableSerial, Cancel));
    }
}
