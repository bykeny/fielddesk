using FieldDesk.Api.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace FieldDesk.Api.Features.Agent;

public record AgentRunResponse(
    Guid Id,
    AgentRunStatus Status,
    AgentOutcome? Outcome,
    string? EscalationReason,
    int Steps,
    int InputTokens,
    int OutputTokens,
    string? Error);

public static class AgentEndpoints
{
    public static void MapAgentEndpoints(this IEndpointRouteBuilder routes) =>
        routes.MapPost("/tickets/{id:guid}/agent-runs", RunAsync).WithTags("Agent");

    private static async Task<Results<Created<AgentRunResponse>, NotFound, ProblemHttpResult>> RunAsync(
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

        return await runner.RunAsync(id, chat) is { } run
            ? TypedResults.Created((string?)null, new AgentRunResponse(
                run.Id, run.Status, run.Outcome, run.EscalationReason, run.StepCount, run.InputTokens,
                run.OutputTokens, run.Error))
            : TypedResults.Problem(
                "The agent can only start on a ticket with status New.", statusCode: StatusCodes.Status409Conflict);
    }
}
