using System.Data.Common;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Agent;
using FieldDesk.Api.Features.Devices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;
using Npgsql;
using static FieldDesk.Tests.ScriptedChatClient;

namespace FieldDesk.Tests;

/// <summary>Database errors right after a reset, and what a restart does with every unfinished decision.</summary>
public class ProposalFailureTests(PostgresFixture postgres)
{
    private static readonly Func<ChatResponse>[] UntilPaused =
    [
        Reply(Call("GetDeviceStatus")),
        Reply(Call("ResetDevice", new { reason = "All met.", category = "data_sync", urgency = "high" }))
    ];

    private static readonly Func<ChatResponse> Escalate =
        Reply(Call("Escalate", new { reason = "Not covered.", category = "other", urgency = "low" }));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task When_saving_fails_after_a_reset_nothing_resets_the_device_again_also_after_a_restart()
    {
        var outage = new AgentDatabaseFailureTests.OutageInterceptor();
        var gateway = new FakeDeviceGateway();
        var chat = new ScriptedChatClient([.. UntilPaused, Escalate]);
        await using var host = await AgentTestHost.StartAsync(
            postgres, chat, AgentTestHost.ResettableSerial, interceptor: outage, gateway: gateway);
        await host.RunAsync();
        var proposal = (await host.GetProposalsAsync()).Single();
        gateway.OnReset = _ =>
        {
            outage.Remaining = int.MaxValue;
            return Task.FromResult(new ResetResult(ResetOutcome.Succeeded));
        };

        await Assert.ThrowsAnyAsync<Exception>(() => host.ApproveAsync(proposal.Id));

        // The first attempt to save and three retries, but no second reset.
        Assert.Equal(4, outage.Count);
        Assert.Single(gateway.Calls);
        outage.Remaining = 0;
        Assert.Equal(ProposedActionStatus.Executing, (await host.GetProposalsAsync()).Single().Status);
        Assert.NotNull((await host.ApproveAsync(proposal.Id)).Refusal);

        await using var restarted = AgentTestHost.Restart(host, chat, gateway);
        Assert.NotNull((await restarted.ApproveAsync(proposal.Id)).Refusal);
        Assert.NotNull((await restarted.RejectAsync(proposal.Id)).Refusal);

        Assert.Single(gateway.Calls);
        Assert.Equal(2, chat.Requests.Count);
        await using var db = PostgresFixture.CreateContext(host.Database);
        var saved = await db.ProposedActions.Include(a => a.AgentRun.Ticket).SingleAsync(Cancel);
        Assert.Equal(
            (ProposedActionStatus.Unknown, AgentRunStatus.Escalated, TicketStatus.Escalated),
            (saved.Status, saved.AgentRun.Status, saved.AgentRun.Ticket.Status));
        Assert.Contains("may have been reset", saved.AgentRun.EscalationReason);
    }

    [Fact]
    public async Task When_only_the_answer_to_the_save_is_lost_the_run_continues()
    {
        var lostAnswer = new LostCommitInterceptor();
        var gateway = new FakeDeviceGateway();
        var chat = new ScriptedChatClient([.. UntilPaused, Escalate]);
        await using var host = await AgentTestHost.StartAsync(
            postgres, chat, AgentTestHost.ResettableSerial, interceptor: lostAnswer, gateway: gateway);
        await host.RunAsync();
        gateway.OnReset = _ =>
        {
            lostAnswer.Remaining = 1;
            return Task.FromResult(new ResetResult(ResetOutcome.Succeeded));
        };

        var decision = await host.ApproveAsync((await host.GetProposalsAsync()).Single().Id);

        Assert.Equal(1, lostAnswer.Count);
        Assert.Single(gateway.Calls);
        // The reason of the model, so the run really continued and was not escalated by the code.
        Assert.Equal(("Not covered.", null, 3), (decision.Run!.EscalationReason, decision.Run.Error, decision.Run.StepCount));
        var saved = (await host.GetProposalsAsync()).Single();
        Assert.Equal(
            (ProposedActionStatus.Succeeded, "Reset done. 2610 unsent records were deleted."), (saved.Status, saved.Result));
    }

    /// <summary>One row for each line of the recovery table, and two for the order in which the lines apply.</summary>
    [Fact]
    public async Task Startup_escalates_unfinished_decisions_and_never_frees_their_tickets()
    {
        var database = postgres.NewDatabase();
        await PostgresFixture.SeedAsync(database);
        await using var db = PostgresFixture.CreateContext(database);
        var deviceId = await db.Devices.Select(d => d.Id).FirstAsync(Cancel);
        var tickets = await db.Tickets.OrderBy(t => t.Id).Take(8).ToListAsync(Cancel);
        const int inTime = 1, late = -1;
        (ProposedActionStatus? Proposal, int Hours, AgentRunStatus Run, TicketStatus Ticket,
            ProposedActionStatus? ProposalAfter, AgentRunStatus RunAfter, TicketStatus TicketAfter, string? Reason)[] rows =
        [
            (ProposedActionStatus.Executing, inTime, AgentRunStatus.AwaitingApproval, TicketStatus.AwaitingApproval,
                ProposedActionStatus.Unknown, AgentRunStatus.Escalated, TicketStatus.Escalated, "may have been reset"),
            // Expiry is only for proposals that nobody has decided.
            (ProposedActionStatus.Executing, late, AgentRunStatus.AwaitingApproval, TicketStatus.AwaitingApproval,
                ProposedActionStatus.Unknown, AgentRunStatus.Escalated, TicketStatus.Escalated, "may have been reset"),
            (ProposedActionStatus.Succeeded, inTime, AgentRunStatus.Running, TicketStatus.Processing,
                ProposedActionStatus.Succeeded, AgentRunStatus.Escalated, TicketStatus.Escalated, "The device was reset"),
            (ProposedActionStatus.Rejected, late, AgentRunStatus.Running, TicketStatus.Processing,
                ProposedActionStatus.Rejected, AgentRunStatus.Escalated, TicketStatus.Escalated, "was not reset"),
            (null, 0, AgentRunStatus.Running, TicketStatus.Processing,
                null, AgentRunStatus.Failed, TicketStatus.New, null),
            (ProposedActionStatus.Pending, inTime, AgentRunStatus.AwaitingApproval, TicketStatus.AwaitingApproval,
                ProposedActionStatus.Pending, AgentRunStatus.AwaitingApproval, TicketStatus.AwaitingApproval, null),
            (ProposedActionStatus.Pending, late, AgentRunStatus.AwaitingApproval, TicketStatus.AwaitingApproval,
                ProposedActionStatus.Expired, AgentRunStatus.Escalated, TicketStatus.Escalated, "was not reset"),
            // Finished runs stay as they are.
            (ProposedActionStatus.Succeeded, late, AgentRunStatus.Completed, TicketStatus.DraftReady,
                ProposedActionStatus.Succeeded, AgentRunStatus.Completed, TicketStatus.DraftReady, null)
        ];
        foreach (var (ticket, row) in tickets.Zip(rows))
        {
            ticket.Status = row.Ticket;
            var run = new AgentRun { Ticket = ticket, Status = row.Run, Model = "test", PromptVersion = "1" };
            db.AgentRuns.Add(run);
            if (row.Proposal is { } status)
            {
                var decided = status != ProposedActionStatus.Pending;
                db.ProposedActions.Add(new ProposedAction
                {
                    AgentRun = run, DeviceId = deviceId, ToolCallId = "reset", ToolName = "ResetDevice", Reason = "Test",
                    Status = status, ExpiresAt = DateTimeOffset.UtcNow.AddHours(row.Hours),
                    DecidedBy = decided ? "Someone" : null, DecidedAt = decided ? DateTimeOffset.UtcNow : null
                });
            }
        }

        await db.SaveChangesAsync(Cancel);
        var gateway = new FakeDeviceGateway();

        // Twice, because a second restart must change nothing more.
        for (var start = 0; start < 2; start++)
        {
            await using var api = new ApiFactory(database, gateway: gateway);
            api.CreateClient().Dispose();
        }

        db.ChangeTracker.Clear();
        var runs = await db.AgentRuns.Include(r => r.Ticket).OrderBy(r => r.TicketId).ToListAsync(Cancel);
        var proposals = await db.ProposedActions.ToDictionaryAsync(a => a.AgentRunId, Cancel);
        Assert.Equal(
            rows.Select(r => (r.ProposalAfter, r.RunAfter, r.TicketAfter)),
            runs.Select(r => (proposals.GetValueOrDefault(r.Id)?.Status, r.Status, r.Ticket.Status)));
        Assert.All(rows.Zip(runs), pair =>
        {
            Assert.Equal(pair.First.Reason is null, pair.Second.EscalationReason is null);
            Assert.Contains(pair.First.Reason ?? "", pair.Second.EscalationReason ?? "");
        });
        Assert.Empty(gateway.Calls);
    }

    /// <summary>Fails right after PostgreSQL committed a transaction.</summary>
    private sealed class LostCommitInterceptor : DbTransactionInterceptor
    {
        public int Remaining { get; set; }
        public int Count { get; private set; }

        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (Remaining > 0)
            {
                Remaining--;
                Count++;
                throw new NpgsqlException("The connection was lost after the commit.");
            }

            return Task.CompletedTask;
        }
    }
}
