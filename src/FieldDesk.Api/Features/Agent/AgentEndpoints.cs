using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Tickets;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace FieldDesk.Api.Features.Agent;

public static class AgentEndpoints
{
    public static void MapAgentEndpoints(this IEndpointRouteBuilder routes)
    {
        var agent = routes.MapGroup("/").WithTags("Agent");
        agent.MapPost("/tickets/{id:guid}/agent-runs", RunAsync)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        agent.MapGet("/agent-runs/{id:guid}", GetAsync);
    }

    private static async Task<Results<Created<AgentRunDetails>, NotFound, ProblemHttpResult>> RunAsync(
        Guid id, FieldDeskDbContext db, AgentRunner runner, IServiceProvider services, CancellationToken cancellationToken)
    {
        // Registered only when there is a key.
        if (services.GetService<IChatClient>() is not { } chat)
        {
            return TypedResults.Problem(
                "The agent needs a Gemini API key. Set \"Gemini:ApiKey\" and restart the API.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (!await db.Tickets.AnyAsync(t => t.Id == id, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        // Without the cancellation token, so the run continues when the HTTP client disconnects.
        if (await runner.RunAsync(id, chat) is not { } run)
        {
            return TypedResults.Problem(
                "The agent can only start on a ticket with status New.", statusCode: StatusCodes.Status409Conflict);
        }

        // A failed run is also returned like this: it exists, and its error says what happened.
        return TypedResults.Created($"/agent-runs/{run.Id}", await FindDetailsAsync(db, run.Id, cancellationToken));
    }

    private static async Task<Results<Ok<AgentRunDetails>, NotFound>> GetAsync(
        Guid id, FieldDeskDbContext db, CancellationToken cancellationToken) =>
        await FindDetailsAsync(db, id, cancellationToken) is { } run ? TypedResults.Ok(run) : TypedResults.NotFound();

    private static async Task<AgentRunDetails?> FindDetailsAsync(
        FieldDeskDbContext db, Guid id, CancellationToken cancellationToken)
    {
        var run = await db.AgentRuns.AsNoTracking().Include(r => r.Ticket)
            .SingleOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (run is null)
        {
            return null;
        }

        var draft = await db.TicketMessages
            .Where(m => m.AgentRunId == id)
            .Select(TicketMessageDto.FromMessage)
            .SingleOrDefaultAsync(cancellationToken);
        var proposal = await db.ProposedActions
            .Where(a => a.AgentRunId == id)
            .Select(a => new ProposalDto(a.Id, a.ToolName, a.Reason, a.Status, a.ExpiresAt))
            .SingleOrDefaultAsync(cancellationToken);

        // Only the tool calls leave the history. It also has the prompt and the thought signatures.
        return new AgentRunDetails(
            run.Id, run.TicketId, run.Status, run.Outcome, run.Ticket.Category, run.Ticket.Urgency, run.StepCount,
            run.InputTokens, run.OutputTokens, run.StartedAt, run.FinishedAt, ChatHistory.GetToolCalls(run.ChatHistory),
            draft, run.EscalationReason, proposal, run.Error);
    }
}
