using System.Text.Json;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Seeding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace FieldDesk.Tests;

public class SeedingTests(PostgresFixture postgres)
{
    private static readonly string DevicesPath = Path.Combine(AppContext.BaseDirectory, "devices.json");
    private static readonly string CasesPath = Path.Combine(AppContext.BaseDirectory, "cases.json");

    private readonly string _database = postgres.NewDatabase();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Seeding_loads_all_devices_and_tickets()
    {
        await SeedAsync();

        await AssertCountsAsync(tickets: 10, messages: 10);
    }

    [Fact]
    public async Task Seeding_twice_adds_no_duplicates_and_keeps_other_tickets()
    {
        await SeedAsync();
        var ownTicket = new Ticket { Subject = "Mine", CustomerEmail = "a@b.example" };
        await using (var db = PostgresFixture.CreateContext(_database))
        {
            db.Tickets.Add(ownTicket);
            await db.SaveChangesAsync(Cancel);
        }

        await SeedAsync();

        await AssertCountsAsync(tickets: 11, messages: 10);
        await using var check = PostgresFixture.CreateContext(_database);
        Assert.True(await check.Tickets.AnyAsync(t => t.Id == ownTicket.Id, Cancel));
    }

    [Fact]
    public async Task Seeded_tickets_do_not_contain_the_labelled_answers()
    {
        await SeedAsync();

        await using var db = PostgresFixture.CreateContext(_database);
        var tickets = await db.Tickets.Include(t => t.Messages).ToListAsync(Cancel);
        Assert.All(tickets, ticket =>
        {
            Assert.Null(ticket.Category);
            Assert.Null(ticket.Urgency);
        });
        Assert.DoesNotContain("expected", JsonSerializer.Serialize(tickets), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Seeded_tickets_link_to_their_device_only_when_the_serial_is_known()
    {
        await SeedAsync();

        await using var db = PostgresFixture.CreateContext(_database);
        var tickets = await db.Tickets.Include(t => t.Device).Include(t => t.DeviceModel).ToListAsync(Cancel);

        var van14 = Assert.Single(tickets, t => t.Subject == "Van 14 dead?");
        Assert.Equal("TPX2-00257", van14.Device?.Serial);
        Assert.Equal("TrackPro-X2", van14.DeviceModel?.Code);

        var tracker = Assert.Single(tickets, t => t.Subject == "tracker");
        Assert.Null(tracker.DeviceId);
        Assert.Null(tracker.DeviceModelId);
    }

    [Fact]
    public async Task Seeding_fails_clearly_when_a_file_is_missing()
    {
        var exception = await Assert.ThrowsAsync<SeedException>(() => SeedAsync(casesPath: "missing.json"));

        Assert.Contains("missing.json", exception.Message);
    }

    [Fact]
    public async Task Seeding_fails_clearly_when_a_serial_is_unknown()
    {
        var casesPath = Path.GetTempFileName();
        try
        {
            var json = await File.ReadAllTextAsync(CasesPath, Cancel);
            await File.WriteAllTextAsync(casesPath, json.Replace("TPX2-00257", "TPX2-99999"), Cancel);

            var exception = await Assert.ThrowsAsync<SeedException>(() => SeedAsync(casesPath));

            Assert.Contains("TPX2-99999", exception.Message);
        }
        finally
        {
            File.Delete(casesPath);
        }
    }

    // A new context each time, like a new run of the command.
    private async Task SeedAsync(string? casesPath = null)
    {
        await using var db = PostgresFixture.CreateContext(_database);
        var seeder = new DatabaseSeeder(db, NullLogger<DatabaseSeeder>.Instance);
        await seeder.SeedAsync(DevicesPath, casesPath ?? CasesPath, Cancel);
    }

    private async Task AssertCountsAsync(int tickets, int messages)
    {
        await using var db = PostgresFixture.CreateContext(_database);
        Assert.Equal(1, await db.DeviceModels.CountAsync(Cancel));
        Assert.Equal(8, await db.Devices.CountAsync(Cancel));
        Assert.Equal(tickets, await db.Tickets.CountAsync(Cancel));
        Assert.Equal(messages, await db.TicketMessages.CountAsync(Cancel));
    }
}
