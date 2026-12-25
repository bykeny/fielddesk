namespace FieldDesk.Api.Data;

public class TicketMessage
{
    public Guid Id { get; set; }
    public Guid TicketId { get; set; }
    public MessageAuthor Author { get; set; }
    public MessageStatus Status { get; set; }
    public required string Body { get; set; }

    /// <summary>The original AI draft, kept if a human edits it.</summary>
    public string? AiBody { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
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
