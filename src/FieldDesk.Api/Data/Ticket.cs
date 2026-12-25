namespace FieldDesk.Api.Data;

public class Ticket
{
    public Guid Id { get; set; }
    public required string Subject { get; set; }
    public required string CustomerEmail { get; set; }

    /// <summary>Null until the device is identified.</summary>
    public Guid? DeviceId { get; set; }
    public Device? Device { get; set; }

    public int? DeviceModelId { get; set; }
    public DeviceModel? DeviceModel { get; set; }
    public string? Category { get; set; }
    public string? Urgency { get; set; }
    public TicketStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public List<TicketMessage> Messages { get; } = [];
}

public enum TicketStatus
{
    New,
    Processing,
    AwaitingApproval,
    AwaitingCustomer,
    DraftReady,
    Escalated,
    Resolved
}
