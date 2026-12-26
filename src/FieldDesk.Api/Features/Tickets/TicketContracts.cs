using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using System.Text.Json;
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

/// <summary>Null is allowed, because it means that the text was not changed.</summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property)]
public sealed class NotBlankAttribute() : ValidationAttribute("The {0} field must not be blank.")
{
    public override bool IsValid(object? value) => value is not string text || !string.IsNullOrWhiteSpace(text);
}

/// <param name="Body">The edited text. Null sends the draft as it is.</param>
public record SendMessageRequest([NotBlank, MaxLength(10_000), NoNulCharacters] string? Body = null);

public record CreateReplyRequest([Required, MaxLength(10_000), NoNulCharacters] string Body);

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
    Guid? LatestRunId,
    DeviceSummary? Device,
    List<TicketMessageDto> Messages);

/// <param name="AsOf">When these values were true. The sample devices have a fixed time, so "now" would be wrong.</param>
public record DeviceSummary(
    string Serial,
    string Label,
    string Model,
    string FirmwareVersion,
    int? BatteryPercent,
    string? LastErrorCode,
    DateTimeOffset? LastSeenAt,
    DateTimeOffset AsOf,
    DeviceStatus Status);

/// <summary>
/// The operating values from devices.simulated_status. Only named fields, because the simulated gateway keeps its own
/// keys in the same column. For an offline device these are the last known values.
/// </summary>
public record DeviceStatus(
    string? Mode,
    string? Ignition,
    string? PowerSource,
    decimal? SupplyVoltage,
    string? Network,
    int? UnsentRecords,
    int? FailedSyncs)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public static DeviceStatus Parse(string simulatedStatus) =>
        JsonSerializer.Deserialize<DeviceStatus>(simulatedStatus, JsonOptions)!;
}

public record TicketMessageDto(
    Guid Id,
    MessageAuthor Author,
    MessageStatus Status,
    string Body,
    string? AiBody,
    DateTimeOffset CreatedAt,
    string? DecidedBy,
    DateTimeOffset? DecidedAt,
    List<CitationDto> Citations)
{
    /// <summary>An expression, so that EF Core can translate it to SQL.</summary>
    public static readonly Expression<Func<TicketMessage, TicketMessageDto>> FromMessage = m => new TicketMessageDto(
        m.Id, m.Author, m.Status, m.Body, m.AiBody, m.CreatedAt, m.DecidedBy, m.DecidedAt,
        m.Citations.OrderBy(c => c.Id).Select(c => new CitationDto(c.SourceKey, c.Chunk!.Heading, c.QuotedText)).ToList());
}

/// <param name="Heading">Null after the manual was re-seeded, because it is not part of the saved copy.</param>
public record CitationDto(string SourceKey, string? Heading, string QuotedText);
