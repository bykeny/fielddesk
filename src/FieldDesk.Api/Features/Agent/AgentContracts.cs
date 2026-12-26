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

public record ProposalDto(
    Guid Id, string ToolName, string Reason, ProposedActionStatus Status, DateTimeOffset ExpiresAt);
