using System.Text.Json;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Devices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace FieldDesk.Api.Features.Agent;

/// <param name="Run">The run after it continued or was escalated. Null if the decision was refused.</param>
/// <param name="Refusal">Why nothing was decided.</param>
public record DecisionResult(AgentRun? Run, string? Refusal);

/// <summary>
/// Approves or rejects a reset proposal, then continues the run. Every status change is one conditional update, so only
/// one caller can win. A proposal is Executing before the gateway is called and never becomes Pending again, so no
/// crash, retry or restart can reset the device a second time. Nothing here stops when the HTTP client disconnects.
/// </summary>
public class ProposalDecisions(
    FieldDeskDbContext db, IDeviceGateway gateway, AgentRunner runner, AgentSettings settings,
    ILogger<ProposalDecisions> logger)
{
    public const string ExpiredResult = "The proposal expired before anyone decided.";

    /// <summary>
    /// How long a reset with an unknown result blocks other resets of the device. Every proposal from before that result
    /// has expired by then. The extra hour covers one that was made while the gateway was still working.
    /// </summary>
    private static readonly TimeSpan UnknownResetBlock = AgentTools.ProposalLifetime + TimeSpan.FromHours(1);

    /// <summary>After this the result is unknown, because the device may still have been reset.</summary>
    public TimeSpan GatewayTimeLimit { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The proposal must exist.</summary>
    public async Task<DecisionResult> ApproveAsync(Guid proposalId, string? note, IChatClient chat)
    {
        var proposal = await db.ProposedActions.AsNoTracking().SingleAsync(a => a.Id == proposalId);
        if (!await ClaimAsync(proposal, note))
        {
            return await RefuseAsync(proposalId);
        }

        var (status, result, history) = await ResetAsync(proposal);
        var saved = false;
        try
        {
            // Repeats only the save, never the reset.
            await DatabaseRetry.RunAsync(
                async () => saved = await SaveResultAsync(proposal, status, result, history));
        }
        catch (Exception exception)
        {
            logger.LogCritical(
                exception, "Could not save that proposal {ProposalId} is {Status}. Restart the API to escalate its ticket",
                proposalId, status);
            throw;
        }

        return saved && status == ProposedActionStatus.Succeeded
            ? new DecisionResult(await runner.ContinueAsync(proposal.AgentRunId, chat), null)
            : await GetRunAsync(proposal);
    }

    /// <summary>The proposal must exist. The device is never touched.</summary>
    public async Task<DecisionResult> RejectAsync(Guid proposalId, string note, IChatClient chat)
    {
        var proposal = await db.ProposedActions.AsNoTracking().SingleAsync(a => a.Id == proposalId);
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var now = DateTimeOffset.UtcNow;
            var changed = await db.ProposedActions
                .Where(a => a.Id == proposalId && a.Status == ProposedActionStatus.Pending && a.ExpiresAt > now)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.Status, ProposedActionStatus.Rejected)
                    .SetProperty(a => a.DecidedBy, settings.SupportAgentName)
                    .SetProperty(a => a.DecidedAt, now)
                    .SetProperty(a => a.DecisionNote, note));
            if (changed > 0)
            {
                await ResumeRunAsync(
                    proposal.AgentRunId, await CreateHistoryAsync(proposal, new { Status = "rejected", Note = note }));
                await transaction.CommitAsync();
            }
            else
            {
                await transaction.RollbackAsync();
                return await RefuseAsync(proposalId);
            }
        }

        return new DecisionResult(await runner.ContinueAsync(proposal.AgentRunId, chat), null);
    }

    /// <summary>Committed before the gateway is called, so a crash after this leaves a trace.</summary>
    private async Task<bool> ClaimAsync(ProposedAction proposal, string? note)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        // Two tickets can have a proposal for the same device. The lock makes their claims wait for each other, so the
        // second one sees that the first is Executing. It ends with this transaction, before the gateway needs the row.
        // An Unknown reset blocks too, because the device data may not show yet that it happened.
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM devices WHERE id = {proposal.DeviceId} FOR UPDATE");
        var now = DateTimeOffset.UtcNow;
        var blockedSince = now - UnknownResetBlock;
        var changed = await db.ProposedActions
            .Where(a => a.Id == proposal.Id && a.Status == ProposedActionStatus.Pending && a.ExpiresAt > now
                && !db.ProposedActions.Any(
                    other => other.DeviceId == a.DeviceId
                        && (other.Status == ProposedActionStatus.Executing
                            || (other.Status == ProposedActionStatus.Unknown && other.DecidedAt > blockedSince))))
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, ProposedActionStatus.Executing)
                .SetProperty(a => a.DecidedBy, settings.SupportAgentName)
                .SetProperty(a => a.DecidedAt, now)
                .SetProperty(a => a.DecisionNote, note));
        await transaction.CommitAsync();
        return changed > 0;
    }

    /// <summary>Explains why a decision changed nothing. If the proposal has expired, this also escalates it.</summary>
    private async Task<DecisionResult> RefuseAsync(Guid proposalId)
    {
        var proposal = await db.ProposedActions.AsNoTracking().SingleAsync(a => a.Id == proposalId);
        if (proposal.Status != ProposedActionStatus.Pending)
        {
            return new DecisionResult(null, $"The proposal can no longer be decided. Its status is {proposal.Status}.");
        }

        if (proposal.ExpiresAt > DateTimeOffset.UtcNow)
        {
            var blockedSince = DateTimeOffset.UtcNow - UnknownResetBlock;
            if (await db.ProposedActions.AnyAsync(a => a.DeviceId == proposal.DeviceId
                && a.Status == ProposedActionStatus.Unknown && a.DecidedAt > blockedSince))
            {
                return new DecisionResult(
                    null, "An earlier reset of this device may have happened. Check the device first. "
                    + "This proposal can still be rejected.");
            }

            return new DecisionResult(
                null, "Another reset of this device is not finished. Try again later, or restart the API if it was interrupted.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync();
        await ResetEscalation.EndProposalAsync(
            db, proposal, ProposedActionStatus.Pending, ProposedActionStatus.Expired, ExpiredResult);
        await transaction.CommitAsync();
        return new DecisionResult(null, "The proposal has expired. The ticket was escalated.");
    }

    /// <summary>
    /// Checks the device again and calls the gateway, at most once. Never throws, because the proposal is already
    /// Executing. The history is only set after a success.
    /// </summary>
    private async Task<(ProposedActionStatus Status, string Result, string? History)> ResetAsync(ProposedAction proposal)
    {
        string history;
        int? unsentRecords;
        try
        {
            // Before the reset, so a history that cannot continue is found while nothing is deleted yet.
            history = await CreateHistoryAsync(proposal, new { Status = "reset_done" });
            var device = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == proposal.DeviceId);
            if (!ResetRules.AreMetBy(device))
            {
                return (ProposedActionStatus.Failed, $"The device no longer meets the rules. {ResetRules.Description}", null);
            }

            unsentRecords = ResetRules.GetUnsentRecords(device);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "The checks before the reset of proposal {ProposalId} failed", proposal.Id);
            return (ProposedActionStatus.Failed, "The checks before the reset failed. See the log.", null);
        }

        try
        {
            using var timeLimit = new CancellationTokenSource(GatewayTimeLimit);
            // WaitAsync, because a gateway could ignore the token.
            var reset = await gateway.ResetAsync(proposal.DeviceId, proposal.Id, timeLimit.Token)
                .WaitAsync(timeLimit.Token);
            return reset.Outcome switch
            {
                ResetOutcome.Succeeded => (
                    ProposedActionStatus.Succeeded,
                    $"Reset done. {unsentRecords?.ToString() ?? "An unknown number of"} unsent records were deleted.",
                    history),
                ResetOutcome.Failed => (ProposedActionStatus.Failed, $"The reset failed. {reset.Error}".Trim(), null),
                _ => (ProposedActionStatus.Unknown, $"The result of the reset is unknown. {reset.Error}".Trim(), null)
            };
        }
        // Every error: the request may have reached the device before it.
        catch (Exception exception)
        {
            logger.LogError(exception, "The result of the reset of proposal {ProposalId} is unknown", proposal.Id);
            return (ProposedActionStatus.Unknown, "The device did not confirm the reset.", null);
        }
    }

    /// <summary>
    /// Saves the result, the run and the ticket together. Safe to repeat: if an earlier attempt was committed and only
    /// its answer was lost, this one changes nothing and also returns true.
    /// </summary>
    private async Task<bool> SaveResultAsync(
        ProposedAction proposal, ProposedActionStatus status, string result, string? history)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        bool changed;
        if (status == ProposedActionStatus.Succeeded)
        {
            changed = await db.ProposedActions
                .Where(a => a.Id == proposal.Id && a.Status == ProposedActionStatus.Executing)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.Status, status)
                    .SetProperty(a => a.Result, result)) > 0;
            if (changed)
            {
                await ResumeRunAsync(proposal.AgentRunId, history!);
            }
        }
        else
        {
            changed = await ResetEscalation.EndProposalAsync(
                db, proposal, ProposedActionStatus.Executing, status, result);
        }

        if (!changed)
        {
            return await db.ProposedActions.AnyAsync(a => a.Id == proposal.Id && a.Status == status);
        }

        await transaction.CommitAsync();
        return true;
    }

    private async Task ResumeRunAsync(Guid runId, string history)
    {
        await db.AgentRuns
            .Where(r => r.Id == runId && r.Status == AgentRunStatus.AwaitingApproval)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, AgentRunStatus.Running)
                .SetProperty(r => r.Outcome, (AgentOutcome?)null)
                .SetProperty(r => r.ChatHistory, history));
        await db.Tickets
            .Where(t => db.AgentRuns.Any(r => r.Id == runId && r.TicketId == t.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TicketStatus.Processing));
    }

    private async Task<string> CreateHistoryAsync(ProposedAction proposal, object result) =>
        ChatHistory.ReplaceResetResult(
            await db.AgentRuns.Where(r => r.Id == proposal.AgentRunId).Select(r => r.ChatHistory).SingleAsync(),
            JsonSerializer.SerializeToElement(result, AgentTools.JsonOptions));

    private async Task<DecisionResult> GetRunAsync(ProposedAction proposal) =>
        new(await db.AgentRuns.AsNoTracking().SingleAsync(r => r.Id == proposal.AgentRunId), null);
}
