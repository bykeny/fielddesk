using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Agent;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace FieldDesk.Api.Features.Tickets;

/// <summary>
/// What a person does with a draft or an escalated ticket. "Sent" is only a status: no email leaves the app.
/// Message and ticket change in one transaction, and each update repeats the status it expects. If two people decide at
/// the same time, the second update waits for the first, finds another status and changes nothing.
/// </summary>
public static class ReplyEndpoints
{
    public static void MapReplyEndpoints(this IEndpointRouteBuilder routes)
    {
        var replies = routes.MapGroup("/").WithTags("Replies");
        replies.MapPost("/messages/{id:guid}/send", SendAsync)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);
        replies.MapPost("/messages/{id:guid}/reject", RejectAsync)
            .ProducesProblem(StatusCodes.Status409Conflict);
        replies.MapPost("/tickets/{id:guid}/replies", ReplyAsync)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    // The request is nullable, so an unchanged draft can be sent without a body.
    private static async Task<Results<Ok<TicketDetails>, NotFound, ProblemHttpResult>> SendAsync(
        Guid id, SendMessageRequest? request, FieldDeskDbContext db, AgentSettings settings,
        CancellationToken cancellationToken)
    {
        var message = await db.TicketMessages.AsNoTracking().Include(m => m.Citations)
            .SingleOrDefaultAsync(m => m.Id == id, cancellationToken);
        if (message is null)
        {
            return TypedResults.NotFound();
        }

        var text = request?.Body ?? message.Body;
        var aiBody = text == message.Body ? null : message.Body;
        // The agent must cite a source in an answer, so a draft without one is a question.
        var ticketStatus = message.Citations.Count > 0 ? TicketStatus.Resolved : TicketStatus.AwaitingCustomer;
        return await DecideAsync(
            message, MessageStatus.Sent, text, aiBody, ticketStatus, db, settings, cancellationToken);
    }

    private static async Task<Results<Ok<TicketDetails>, NotFound, ProblemHttpResult>> RejectAsync(
        Guid id, FieldDeskDbContext db, AgentSettings settings, CancellationToken cancellationToken)
    {
        var message = await db.TicketMessages.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id, cancellationToken);
        return message is null
            ? TypedResults.NotFound()
            : await DecideAsync(
                message, MessageStatus.Rejected, message.Body, aiBody: null, TicketStatus.Escalated, db, settings,
                cancellationToken);
    }

    private static async Task<Results<Ok<TicketDetails>, NotFound, ProblemHttpResult>> ReplyAsync(
        Guid id, CreateReplyRequest request, FieldDeskDbContext db, AgentSettings settings,
        CancellationToken cancellationToken)
    {
        if (!await db.Tickets.AnyAsync(t => t.Id == id, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await MoveTicketAsync(db, id, TicketStatus.Escalated, TicketStatus.Resolved, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return await RefuseAsync(db, id, "Only an escalated ticket can get a reply from a person.", cancellationToken);
        }

        db.TicketMessages.Add(new TicketMessage
        {
            TicketId = id,
            Author = MessageAuthor.Agent,
            Status = MessageStatus.Sent,
            Body = request.Body,
            DecidedBy = settings.SupportAgentName,
            DecidedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.Ok(await TicketEndpoints.FindDetailsAsync(db, settings, id, cancellationToken));
    }

    private static async Task<Results<Ok<TicketDetails>, NotFound, ProblemHttpResult>> DecideAsync(
        TicketMessage message, MessageStatus status, string body, string? aiBody, TicketStatus ticketStatus,
        FieldDeskDbContext db, AgentSettings settings, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var changed = await db.TicketMessages
            .Where(m => m.Id == message.Id && m.Author == MessageAuthor.Ai && m.Status == MessageStatus.Draft)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.Status, status)
                .SetProperty(m => m.Body, body)
                .SetProperty(m => m.AiBody, aiBody)
                .SetProperty(m => m.DecidedBy, settings.SupportAgentName)
                .SetProperty(m => m.DecidedAt, now), cancellationToken);
        if (changed == 0
            || !await MoveTicketAsync(db, message.TicketId, TicketStatus.DraftReady, ticketStatus, cancellationToken))
        {
            // Also undoes the change to the message if only the ticket had the wrong status.
            await transaction.RollbackAsync(cancellationToken);
            return await RefuseAsync(
                db, message.TicketId, "Only an open AI draft can be sent or rejected.", cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return TypedResults.Ok(
            await TicketEndpoints.FindDetailsAsync(db, settings, message.TicketId, cancellationToken));
    }

    private static async Task<bool> MoveTicketAsync(
        FieldDeskDbContext db, Guid id, TicketStatus from, TicketStatus to, CancellationToken cancellationToken) =>
        await db.Tickets.Where(t => t.Id == id && t.Status == from)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, to), cancellationToken) > 0;

    private static async Task<ProblemHttpResult> RefuseAsync(
        FieldDeskDbContext db, Guid ticketId, string rule, CancellationToken cancellationToken)
    {
        var status = await db.Tickets.Where(t => t.Id == ticketId).Select(t => t.Status).SingleAsync(cancellationToken);
        return TypedResults.Problem(
            $"{rule} The status of this ticket is {status}.", statusCode: StatusCodes.Status409Conflict);
    }
}
