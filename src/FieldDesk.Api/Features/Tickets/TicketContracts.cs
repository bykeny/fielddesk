using System.ComponentModel.DataAnnotations;
using FieldDesk.Api.Data;

namespace FieldDesk.Api.Features.Tickets;

public record CreateTicketRequest(
    [Required, MaxLength(200)] string Subject,
    [Required, MaxLength(10_000)] string Body,
    [Required, EmailAddress, MaxLength(254)] string CustomerEmail,
    string? DeviceSerial);

public record TicketListResponse(List<TicketListItem> Items, int Page, int PageSize, int TotalCount);

public record TicketListItem(
    Guid Id,
    string Subject,
    string CustomerEmail,
    TicketStatus Status,
    string? Category,
    string? Urgency,
    string? DeviceSerial,
    string? DeviceLabel,
    DateTimeOffset CreatedAt);

public record TicketDetails(
    Guid Id,
    string Subject,
    string CustomerEmail,
    TicketStatus Status,
    string? Category,
    string? Urgency,
    DateTimeOffset CreatedAt,
    DeviceSummary? Device,
    List<TicketMessageDto> Messages);

public record DeviceSummary(
    string Serial,
    string Label,
    string Model,
    string FirmwareVersion,
    int? BatteryPercent,
    string? LastErrorCode,
    DateTimeOffset? LastSeenAt);

public record TicketMessageDto(
    Guid Id, MessageAuthor Author, MessageStatus Status, string Body, DateTimeOffset CreatedAt);
