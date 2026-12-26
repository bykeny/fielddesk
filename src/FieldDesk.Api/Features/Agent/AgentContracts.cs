using System.ComponentModel.DataAnnotations;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Tickets;

namespace FieldDesk.Api.Features.Agent;

public record AgentRunDetails(
    Guid Id,
    Guid TicketId,
    AgentRunStatus Status,
    AgentOutcome? Outcome,
    string? Category,
    string? Urgency,
    int Steps,
    int InputTokens,
    int OutputTokens,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    List<ToolCall> ToolCalls,
    TicketMessageDto? Draft,
    string? EscalationReason,
    ProposalDto? Proposal,
    string? Error);

/// <summary>One call that the model made. The error is set when the call was refused.</summary>
public record ToolCall(string Name, IDictionary<string, object?>? Arguments, string? Error);

/// <param name="UnsentRecords">What the device holds now, so 0 after a reset. The result says how many were deleted.</param>
/// <param name="Rules">
/// The rules with the device's current values. Empty after the decision, because a reset itself changes these values.
/// They only inform the human: approving checks them again.
/// </param>
public record ProposalDto(
    Guid Id,
    string ToolName,
    string Reason,
    ProposedActionStatus Status,
    DateTimeOffset ExpiresAt,
    string DeviceSerial,
    string DeviceLabel,
    int? UnsentRecords,
    List<ResetRuleResult> Rules,
    string? DecidedBy,
    DateTimeOffset? DecidedAt,
    string? DecisionNote,
    string? Result);

/// <param name="CustomerAcceptedDataLoss">Code cannot check the consent, so the human confirms it here.</param>
public record ApproveRequest(
    [AllowedValues(true, ErrorMessage = "Confirm that the customer accepted the loss of all unsent records.")]
    bool CustomerAcceptedDataLoss,
    [MaxLength(1000), NoNulCharacters] string? Note = null);

/// <param name="Note">The agent reads it, so it is sent to Google.</param>
public record RejectRequest([Required, MaxLength(1000), NoNulCharacters] string Note);
