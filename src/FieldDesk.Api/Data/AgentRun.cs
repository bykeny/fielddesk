namespace FieldDesk.Api.Data;

/// <summary>One attempt by the agent to handle a ticket.</summary>
public class AgentRun
{
    public Guid Id { get; set; }
    public Guid TicketId { get; set; }
    public Ticket Ticket { get; set; } = null!;
    public AgentRunStatus Status { get; set; }

    /// <summary>Null until the run ends or waits for approval. A failed run has no outcome.</summary>
    public AgentOutcome? Outcome { get; set; }

    public string? EscalationReason { get; set; }

    /// <summary>All messages as JSON, written and read by ChatHistory.</summary>
    public string ChatHistory { get; set; } = "[]";

    /// <summary>The number of model calls.</summary>
    public int StepCount { get; set; }

    public required string Model { get; set; }
    public required string PromptVersion { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
}

public enum AgentRunStatus
{
    Running,
    AwaitingApproval,
    Completed,
    Escalated,
    Failed
}

public enum AgentOutcome
{
    Draft,
    Clarify,
    ProposeAction,
    Escalate
}
