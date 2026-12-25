using System.Net.Http.Json;
using FieldDesk.Api.Features.Seeding;
using FieldDesk.Api.Features.Tickets;
using Microsoft.EntityFrameworkCore;

namespace FieldDesk.Tests;

public class SeedingTests(PostgresFixture postgres)
{
    private static readonly string CasesPath = Path.Combine(AppContext.BaseDirectory, "cases.json");

    private readonly string _database = postgres.NewDatabase();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Seeding_loads_all_devices_and_tickets()
    {
        await PostgresFixture.SeedAsync(_database);

        await AssertCountsAsync(tickets: 10, messages: 10);
    }

    [Fact]
    public async Task Seeding_twice_adds_no_duplicates_and_keeps_tickets_created_through_the_api()
    {
        await PostgresFixture.SeedAsync(_database);
        await using var api = new ApiFactory(_database);
        using var client = api.CreateClient();
        var response = await client.PostAsJsonAsync(
            "/tickets", new CreateTicketRequest("Mine", "Hello", "a@b.example", null), Cancel);
        response.EnsureSuccessStatusCode();

        await PostgresFixture.SeedAsync(_database);

        await AssertCountsAsync(tickets: 11, messages: 11);
        using var afterSeeding = await client.GetAsync(response.Headers.Location, Cancel);
        afterSeeding.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Seeded_tickets_do_not_contain_the_labelled_answers()
    {
        await PostgresFixture.SeedAsync(_database);

        await using var db = PostgresFixture.CreateContext(_database);
        var tickets = await db.Tickets.ToListAsync(Cancel);
        Assert.All(tickets, ticket =>
        {
            Assert.Null(ticket.Category);
            Assert.Null(ticket.Urgency);
        });

        await using var api = new ApiFactory(_database);
        using var client = api.CreateClient();
        foreach (var url in tickets.Select(t => $"/tickets/{t.Id}").Prepend("/tickets"))
        {
            var body = await client.GetStringAsync(url, Cancel);
            Assert.DoesNotContain("expected", body, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Seeded_tickets_link_to_their_device_only_when_the_serial_is_known()
    {
        await PostgresFixture.SeedAsync(_database);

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
        var exception = await Assert.ThrowsAsync<SeedException>(() => PostgresFixture.SeedAsync(_database, "missing.json"));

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

            var exception = await Assert.ThrowsAsync<SeedException>(() =>
                PostgresFixture.SeedAsync(_database, casesPath));

            Assert.Contains("TPX2-99999", exception.Message);
        }
        finally
        {
            File.Delete(casesPath);
        }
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
