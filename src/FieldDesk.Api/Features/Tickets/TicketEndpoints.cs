using System.ComponentModel.DataAnnotations;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Agent;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace FieldDesk.Api.Features.Tickets;

public static class TicketEndpoints
{
    public static void MapTicketEndpoints(this IEndpointRouteBuilder routes)
    {
        var tickets = routes.MapGroup("/tickets").WithTags("Tickets");
        tickets.MapGet("/", ListAsync);
        tickets.MapGet("/{id:guid}", GetAsync);
        tickets.MapPost("/", CreateAsync);
    }

    // "?status=DraftReady&status=Escalated" lists tickets with either status.
    // The upper limit on page keeps (page - 1) * pageSize inside an int.
    private static async Task<Results<Ok<TicketListResponse>, ValidationProblem>> ListAsync(
        FieldDeskDbContext db,
        CancellationToken cancellationToken,
        string[]? status = null,
        [Range(1, 1_000_000)] int page = 1,
        [Range(1, 100)] int pageSize = 20)
    {
        IQueryable<Ticket> query = db.Tickets;
        // An empty "?status=" means every status.
        var names = (status ?? []).Where(s => s.Length > 0).ToList();
        if (names.Count > 0)
        {
            // Compare names, because Enum.TryParse would also accept numbers such as "1".
            var statuses = Enum.GetValues<TicketStatus>()
                .Where(s => names.Contains(s.ToString(), StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (names.Any(n => !statuses.Any(s => s.ToString().Equals(n, StringComparison.OrdinalIgnoreCase))))
            {
                return Invalid("status", $"Use one of: {string.Join(", ", Enum.GetNames<TicketStatus>())}.");
            }

            query = query.Where(t => statuses.Contains(t.Status));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(t => t.CreatedAt).ThenBy(t => t.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(t => new TicketListItem(
                t.Id, t.Subject, t.CustomerEmail, t.Status, t.Category, t.Urgency,
                t.Device!.Serial, t.Device.Label, t.CreatedAt))
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(new TicketListResponse(items, page, pageSize, totalCount));
    }

    private static async Task<Results<Ok<TicketDetails>, NotFound>> GetAsync(
        Guid id, FieldDeskDbContext db, AgentSettings settings, CancellationToken cancellationToken)
    {
        var ticket = await FindDetailsAsync(db, settings, id, cancellationToken);
        return ticket is null ? TypedResults.NotFound() : TypedResults.Ok(ticket);
    }

    private static async Task<Results<Created<TicketDetails>, ValidationProblem>> CreateAsync(
        CreateTicketRequest request, FieldDeskDbContext db, AgentSettings settings, CancellationToken cancellationToken)
    {
        Device? device = null;
        if (request.DeviceSerial is not null)
        {
            device = await db.Devices.SingleOrDefaultAsync(
                d => d.Serial == request.DeviceSerial, cancellationToken);
            if (device is null)
            {
                return Invalid("deviceSerial", "No device has this serial.");
            }
        }

        var ticket = new Ticket
        {
            Subject = request.Subject,
            CustomerEmail = request.CustomerEmail,
            DeviceId = device?.Id,
            DeviceModelId = device?.DeviceModelId
        };
        ticket.Messages.Add(new TicketMessage
        {
            Author = MessageAuthor.Customer,
            Status = MessageStatus.Received,
            Body = request.Body
        });
        db.Tickets.Add(ticket);
        await db.SaveChangesAsync(cancellationToken);

        // Read it back, so POST and GET return exactly the same shape.
        var details = await FindDetailsAsync(db, settings, ticket.Id, cancellationToken);
        return TypedResults.Created($"/tickets/{ticket.Id}", details);
    }

    internal static Task<TicketDetails?> FindDetailsAsync(
        FieldDeskDbContext db, AgentSettings settings, Guid id, CancellationToken cancellationToken)
    {
        var asOf = (settings.DevicesAsOf ?? DateTimeOffset.UtcNow).ToUniversalTime();
        return db.Tickets
            .Where(t => t.Id == id)
            .Select(t => new TicketDetails(
                t.Id, t.Subject, t.CustomerEmail, t.Status, t.Category, t.Urgency, t.CreatedAt,
                db.AgentRuns.Where(r => r.TicketId == t.Id)
                    .OrderByDescending(r => r.StartedAt).ThenBy(r => r.Id)
                    .Select(r => (Guid?)r.Id)
                    .FirstOrDefault(),
                t.Device == null
                    ? null
                    : new DeviceSummary(
                        t.Device.Serial, t.Device.Label, t.Device.DeviceModel.Name, t.Device.FirmwareVersion,
                        t.Device.BatteryPercent, t.Device.LastErrorCode, t.Device.LastSeenAt,
                        asOf, DeviceStatus.Parse(t.Device.SimulatedStatus)),
                t.Messages.AsQueryable()
                    .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id)
                    .Select(TicketMessageDto.FromMessage)
                    .ToList()))
            .SingleOrDefaultAsync(cancellationToken);
    }

    private static ValidationProblem Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
