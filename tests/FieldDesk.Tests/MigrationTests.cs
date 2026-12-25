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
    }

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
