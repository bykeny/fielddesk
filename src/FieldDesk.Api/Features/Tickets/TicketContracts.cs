using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using FieldDesk.Api.Data;

namespace FieldDesk.Api.Features.Tickets;

public record CreateTicketRequest(
    [Required, MaxLength(200), NoNulCharacters] string Subject,
    [Required, MaxLength(10_000), NoNulCharacters] string Body,
    [Required, EmailAddress, MaxLength(254), NoNulCharacters] string CustomerEmail,
    [NoNulCharacters] string? DeviceSerial);

/// <summary>PostgreSQL text cannot store the NUL character (U+0000), so reject it before it gets there.</summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property)]
public sealed class NoNulCharactersAttribute()
    : ValidationAttribute("The {0} field must not contain NUL characters.")
{
    public override bool IsValid(object? value) => value is not string text || !text.Contains('\0');
}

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
    Guid Id,
    MessageAuthor Author,
    MessageStatus Status,
    string Body,
    DateTimeOffset CreatedAt,
    List<CitationDto> Citations)
{
    /// <summary>An expression, so that EF Core can translate it to SQL.</summary>
    public static readonly Expression<Func<TicketMessage, TicketMessageDto>> FromMessage = m => new TicketMessageDto(
        m.Id, m.Author, m.Status, m.Body, m.CreatedAt,
        m.Citations.OrderBy(c => c.Id).Select(c => new CitationDto(c.SourceKey, c.QuotedText)).ToList());
}

public record CitationDto(string SourceKey, string QuotedText);
