using FieldDesk.Api.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FieldDesk.Api.Features.Agent;

/// <summary>
/// Frees the tickets of runs that were cut off when the API stopped. A run lives inside one API process, so at startup
/// no run can really be Running. This assumes that there is only one API.
/// </summary>
public static class AgentRecovery
{
    public static async Task RecoverAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<AgentRunner>>();
        var db = scope.ServiceProvider.GetRequiredService<FieldDeskDbContext>();
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            // Tickets first, because they are found through the runs that are still Running.
            await db.Tickets
                .Where(t => t.Status == TicketStatus.Processing
                    && db.AgentRuns.Any(r => r.TicketId == t.Id && r.Status == AgentRunStatus.Running))
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TicketStatus.New));
            var count = await db.AgentRuns
                .Where(r => r.Status == AgentRunStatus.Running)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, AgentRunStatus.Failed)
                    .SetProperty(r => r.Error, "The API stopped during this run.")
                    .SetProperty(r => r.FinishedAt, DateTimeOffset.UtcNow));
            await transaction.CommitAsync();
            if (count > 0)
            {
                logger.LogWarning("Marked {Count} interrupted agent runs as Failed", count);
            }
        }
        // The API must still start, so that /health can report the problem. EF Core can wrap connection errors.
        catch (Exception exception) when (exception is NpgsqlException or { InnerException: NpgsqlException })
        {
            logger.LogError(exception, "Could not check for interrupted agent runs. Restart the API when the database works");
        }
    }
}
