namespace FieldDesk.Api.Data;

/// <summary>A risky action that the agent asked for. Nothing happens until a human approves it.</summary>
public class ProposedAction
{
    /// <summary>Also the idempotency key.</summary>
    public Guid Id { get; set; }

    public Guid AgentRunId { get; set; }
    public AgentRun AgentRun { get; set; } = null!;
    public Guid DeviceId { get; set; }
    public Device Device { get; set; } = null!;

    /// <summary>The model's call that this answers when the run continues.</summary>
    public required string ToolCallId { get; set; }

    public required string ToolName { get; set; }
    public required string Reason { get; set; }
    public ProposedActionStatus Status { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public string? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecisionNote { get; set; }
    public string? Result { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public enum ProposedActionStatus
{
    Pending,
    Rejected,
    Expired,
    Executing,
    Succeeded,
    Failed,
    Unknown
}
