using FieldDesk.Api.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FieldDesk.Tests;

public class MigrationTests(PostgresFixture postgres)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migration_applies_to_an_empty_database_and_enables_vector()
    {
        await using var db = PostgresFixture.CreateContext(postgres.NewDatabase());

        await db.Database.MigrateAsync(Cancel);

        Assert.Empty(await db.Database.GetPendingMigrationsAsync(Cancel));
        var extensions = await db.Database
            .SqlQuery<string>($"SELECT extname::text AS \"Value\" FROM pg_extension")
            .ToListAsync(Cancel);
        Assert.Contains("vector", extensions);

        // Reads every mapped column, so a missing table or column fails here.
        Assert.Empty(await db.Devices.ToListAsync(Cancel));
        Assert.Empty(await db.Manuals.ToListAsync(Cancel));
        Assert.Empty(await db.ManualChunks.ToListAsync(Cancel));
        Assert.Empty(await db.Tickets.Include(t => t.Messages).ToListAsync(Cancel));
        Assert.Empty(await db.AgentRuns.ToListAsync(Cancel));
        Assert.Empty(await db.MessageCitations.ToListAsync(Cancel));
        Assert.Empty(await db.ProposedActions.ToListAsync(Cancel));
    }

    [Fact]
    public async Task A_ticket_can_have_only_one_active_run()
    {
        await using var db = PostgresFixture.CreateContext(postgres.NewDatabase());
        await db.Database.MigrateAsync(Cancel);
        var ticket = new Ticket { Subject = "Test", CustomerEmail = "a@b.example" };
        db.AgentRuns.AddRange(
            NewRun(ticket, AgentRunStatus.Failed), NewRun(ticket, AgentRunStatus.Completed),
            NewRun(ticket, AgentRunStatus.AwaitingApproval));
        await db.SaveChangesAsync(Cancel);

        db.AgentRuns.Add(NewRun(ticket, AgentRunStatus.Running));
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Cancel));

        var inner = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, inner.SqlState);
        Assert.Equal("ux_runs_one_active", inner.ConstraintName);
    }

    [Fact]
    public async Task A_citation_keeps_its_key_and_text_when_its_chunk_is_deleted()
    {
        var database = postgres.NewDatabase();
        await PostgresFixture.SeedAsync(database);
        await using var db = PostgresFixture.CreateContext(database);
        var chunk = await db.ManualChunks.OrderBy(c => c.Id).FirstAsync(Cancel);
        var ticket = await db.Tickets.FirstAsync(Cancel);
        var message = new TicketMessage { Author = MessageAuthor.Ai, Status = MessageStatus.Draft, Body = "Draft" };
        message.Citations.Add(new MessageCitation
        {
            ChunkId = chunk.Id, SourceKey = chunk.SourceKey, QuotedText = chunk.Content
        });
        ticket.Messages.Add(message);
        await db.SaveChangesAsync(Cancel);

        // Re-seeding a changed manual deletes its chunks like this.
        await db.ManualChunks.ExecuteDeleteAsync(Cancel);

        var citation = await db.MessageCitations.AsNoTracking().SingleAsync(Cancel);
        Assert.Equal((null, chunk.SourceKey, chunk.Content), (citation.ChunkId, citation.SourceKey, citation.QuotedText));
    }

    private static AgentRun NewRun(Ticket ticket, AgentRunStatus status) =>
        new() { Ticket = ticket, Status = status, Model = "test-model", PromptVersion = "1" };

    [Fact]
    public async Task Database_rejects_an_invalid_ticket_status()
    {
        await using var db = PostgresFixture.CreateContext(postgres.NewDatabase());
        await db.Database.MigrateAsync(Cancel);

        // Raw SQL, because the C# enum cannot hold an invalid value.
        var exception = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
            $"INSERT INTO tickets (subject, customer_email, status) VALUES ('Test', 'a@b.example', 'Nonsense')",
            Cancel));

        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
        Assert.Equal("ck_tickets_status", exception.ConstraintName);
    }
}
