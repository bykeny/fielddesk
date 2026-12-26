using FieldDesk.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace FieldDesk.Api.Features.Agent;

/// <summary>
/// Hands a run with a reset proposal to a human, without asking the model. Such a ticket never goes back to New,
/// because a new run could propose the same reset again. The caller owns the transaction.
/// </summary>
public static class ResetEscalation
{
    /// <summary>
    /// Moves the proposal to a status that needs a human, together with its run and ticket. Returns false and changes
    /// nothing if the proposal no longer has the expected status.
    /// </summary>
    public static async Task<bool> EndProposalAsync(
        FieldDeskDbContext db, ProposedAction proposal, ProposedActionStatus from, ProposedActionStatus to, string result)
    {
        var changed = await db.ProposedActions
            .Where(a => a.Id == proposal.Id && a.Status == from)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, to)
                .SetProperty(a => a.Result, result));
        if (changed == 0)
        {
            return false;
        }

        await EscalateRunAsync(db, proposal.AgentRunId, $"{result} {DescribeReset(to)}", error: null);
        return true;
    }

    /// <summary>Changes nothing if the run has already ended.</summary>
    public static async Task EscalateRunAsync(FieldDeskDbContext db, Guid runId, string reason, string? error)
    {
        var changed = await db.AgentRuns
            .Where(r => r.Id == runId
                && (r.Status == AgentRunStatus.Running || r.Status == AgentRunStatus.AwaitingApproval))
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, AgentRunStatus.Escalated)
                .SetProperty(r => r.Outcome, AgentOutcome.Escalate)
                .SetProperty(r => r.EscalationReason, reason)
                .SetProperty(r => r.Error, error)
                .SetProperty(r => r.FinishedAt, DateTimeOffset.UtcNow));
        if (changed > 0)
        {
            await db.Tickets
                .Where(t => db.AgentRuns.Any(r => r.Id == runId && r.TicketId == t.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TicketStatus.Escalated));
        }
    }

    /// <summary>What the human who takes over must know first.</summary>
    public static string DescribeReset(ProposedActionStatus status) => status switch
    {
        ProposedActionStatus.Succeeded => "The device was reset and its unsent records were deleted.",
        ProposedActionStatus.Executing or ProposedActionStatus.Unknown =>
            "The device may have been reset. Check it before anything else.",
        _ => "The device was not reset."
    };
}
