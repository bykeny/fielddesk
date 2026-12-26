using System.Data.Common;
using System.Net;
using FieldDesk.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using static FieldDesk.Tests.ScriptedChatClient;

namespace FieldDesk.Tests;

/// <summary>Database errors at the worst possible moments of a run.</summary>
public class AgentDatabaseFailureTests(PostgresFixture postgres)
{
    private static readonly object Escalation = new { reason = "Not covered.", category = "other", urgency = "low" };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_finished_run_stays_finished_when_the_answer_to_its_last_save_is_lost()
    {
        var chat = new ScriptedChatClient(
            Reply(Call("AskCustomer", new { question = "Which one?", category = "other", urgency = "normal" })));
        var lostAnswer = new LostAnswerInterceptor();
        await using var host = await AgentTestHost.StartAsync(
            postgres, chat, AgentTestHost.OtherSerial, interceptor: lostAnswer);

        var run = await host.RunAsync();

        Assert.Equal(1, lostAnswer.Count);
        Assert.Equal(
            (AgentRunStatus.Completed, null, TicketStatus.DraftReady), (run.Status, run.Error, run.Ticket.Status));
        Assert.Equal(HttpStatusCode.Conflict, (await host.PostRunAsync()).StatusCode);
        Assert.Single(await host.GetAiMessagesAsync());
    }

    [Fact]
    public async Task A_paused_run_keeps_its_ticket_when_the_answer_to_its_last_save_is_lost()
    {
        var chat = new ScriptedChatClient(
            Reply(Call("GetDeviceStatus")),
            Reply(Call("ResetDevice", new { reason = "All met.", category = "data_sync", urgency = "high" })));
        var lostAnswer = new LostAnswerInterceptor();
        await using var host = await AgentTestHost.StartAsync(
            postgres, chat, AgentTestHost.ResettableSerial, interceptor: lostAnswer);

        var run = await host.RunAsync();

        Assert.Equal(1, lostAnswer.Count);
        Assert.Equal(
            (AgentRunStatus.AwaitingApproval, null, TicketStatus.AwaitingApproval),
            (run.Status, run.Error, run.Ticket.Status));
        Assert.Single(await host.GetProposalsAsync());
    }

    [Fact]
    public async Task A_short_database_outage_during_a_run_frees_the_ticket()
    {
        var outage = new OutageInterceptor();
        var chat = new ScriptedChatClient(Reply(Call("GetDeviceStatus")), Reply(Call("Escalate", Escalation)));
        // The database goes away while the agent waits for the model: once for the run, once for marking it as Failed.
        chat.OnRequest = _ =>
        {
            outage.Remaining = chat.Requests.Count == 1 ? 2 : 0;
            return Task.CompletedTask;
        };
        await using var host = await AgentTestHost.StartAsync(
            postgres, chat, AgentTestHost.OtherSerial, interceptor: outage);

        var run = await host.RunAsync();

        Assert.Equal(2, outage.Count);
        Assert.Equal((AgentRunStatus.Failed, TicketStatus.New), (run.Status, run.Ticket.Status));
        Assert.Equal(AgentRunStatus.Escalated, (await host.RunAsync()).Status);
    }

    [Fact]
    public async Task A_long_outage_stops_the_retries_and_the_next_start_frees_the_ticket()
    {
        var outage = new OutageInterceptor();
        var chat = new ScriptedChatClient(Reply(Call("GetDeviceStatus")))
        {
            OnRequest = _ =>
            {
                outage.Remaining = int.MaxValue;
                return Task.CompletedTask;
            }
        };
        await using var host = await AgentTestHost.StartAsync(
            postgres, chat, AgentTestHost.OtherSerial, interceptor: outage);

        using var response = await host.PostRunAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        // The run itself, then the first attempt to mark it as Failed and three retries.
        Assert.Equal(5, outage.Count);

        await using var restarted = new ApiFactory(host.Database);
        using var client = restarted.CreateClient();
        await using var db = PostgresFixture.CreateContext(host.Database);
        Assert.Equal(AgentRunStatus.Failed, (await db.AgentRuns.SingleAsync(Cancel)).Status);
        Assert.Equal(TicketStatus.New, (await db.Tickets.SingleAsync(t => t.Id == host.TicketId, Cancel)).Status);
    }

    /// <summary>Fails right after PostgreSQL committed the save that ended or paused the run.</summary>
    private sealed class LostAnswerInterceptor : SaveChangesInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<AgentRun>().Any(r => r.Entity.Status != AgentRunStatus.Running))
            {
                Count++;
                throw new NpgsqlException("The connection was lost after the commit.");
            }

            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Refuses the next connections, like a database that is restarting.</summary>
    internal sealed class OutageInterceptor : DbConnectionInterceptor
    {
        public int Remaining { get; set; }
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            if (Remaining > 0)
            {
                Remaining--;
                Count++;
                throw new NpgsqlException("The database is restarting.");
            }

            return ValueTask.FromResult(result);
        }
    }
}
