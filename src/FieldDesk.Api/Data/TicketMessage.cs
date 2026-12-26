namespace FieldDesk.Api.Data;

public class TicketMessage
{
    public Guid Id { get; set; }
    public Guid TicketId { get; set; }

    /// <summary>The run that wrote this message. Null for messages from people.</summary>
    public Guid? AgentRunId { get; set; }
    public AgentRun? AgentRun { get; set; }

    public MessageAuthor Author { get; set; }
    public MessageStatus Status { get; set; }
    public required string Body { get; set; }

    /// <summary>The original AI draft, kept if a human edits it.</summary>
    public string? AiBody { get; set; }

    /// <summary>Who sent or rejected the draft, or wrote the reply. Null for a customer message and an open draft.</summary>
    public string? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public List<MessageCitation> Citations { get; } = [];
}

public enum MessageAuthor
{
    Customer,
    Ai,
    Agent
}

public enum MessageStatus
{
    Received,
    Draft,
    Sent,
    Rejected
}
