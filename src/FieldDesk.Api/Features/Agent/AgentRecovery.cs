using FieldDesk.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace FieldDesk.Api.Features.Agent;

/// <summary>
/// Cleans up after a stop of the API. Runs and resets live inside one API process, so at startup none of them can
/// really be in progress. This assumes that there is only one API.
/// </summary>
public static class AgentRecovery
{
    private const string Stopped = "The API stopped during this run.";

    public static async Task RecoverAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<AgentRunner>>();
        var db = scope.ServiceProvider.GetRequiredService<FieldDeskDbContext>();
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            // First, so that only runs without a proposal are left for the second part.
            var escalated = await EscalateProposalsAsync(db);
            var freed = await FreeTicketsAsync(db);
            await transaction.CommitAsync();
            if (escalated + freed > 0)
            {
                logger.LogWarning(
                    "Escalated {Escalated} tickets with an interrupted or expired reset proposal. "
                    + "Marked {Freed} interrupted agent runs as Failed", escalated, freed);
            }
        }
        // The API must still start, so that /health can report the problem.
        catch (Exception exception) when (DatabaseRetry.IsDatabaseError(exception))
        {
            logger.LogError(exception, "Could not check for interrupted agent runs. Restart the API when the database works");
        }
    }

    /// <summary>These tickets never go back to New, because a new run could propose the same reset again.</summary>
    private static async Task<int> EscalateProposalsAsync(FieldDeskDbContext db)
    {
        var now = DateTimeOffset.UtcNow;
        var proposals = await db.ProposedActions.AsNoTracking()
            .Where(a => a.Status == ProposedActionStatus.Executing
                || (a.Status == ProposedActionStatus.Pending && a.ExpiresAt <= now)
                || (a.Status != ProposedActionStatus.Pending && a.AgentRun.Status == AgentRunStatus.Running))
            .ToListAsync();
        foreach (var proposal in proposals)
        {
            switch (proposal.Status)
            {
                case ProposedActionStatus.Executing:
                    await ResetEscalation.EndProposalAsync(
                        db, proposal, proposal.Status, ProposedActionStatus.Unknown, "The API stopped during the reset.");
                    break;
                case ProposedActionStatus.Pending:
                    await ResetEscalation.EndProposalAsync(
                        db, proposal, proposal.Status, ProposedActionStatus.Expired, ProposalDecisions.ExpiredResult);
                    break;
                default:
                    await ResetEscalation.EscalateRunAsync(
                        db, proposal.AgentRunId,
                        $"The agent did not finish after the decision. {ResetEscalation.DescribeReset(proposal.Status)}",
                        Stopped);
                    break;
            }
        }

        return proposals.Count;
    }

    private static async Task<int> FreeTicketsAsync(FieldDeskDbContext db)
    {
        // Tickets first, because they are found through the runs that are still Running.
        await db.Tickets
            .Where(t => t.Status == TicketStatus.Processing
                && db.AgentRuns.Any(r => r.TicketId == t.Id && r.Status == AgentRunStatus.Running))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TicketStatus.New));
        return await db.AgentRuns
            .Where(r => r.Status == AgentRunStatus.Running)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, AgentRunStatus.Failed)
                .SetProperty(r => r.Error, Stopped)
                .SetProperty(r => r.FinishedAt, DateTimeOffset.UtcNow));
    }
}
