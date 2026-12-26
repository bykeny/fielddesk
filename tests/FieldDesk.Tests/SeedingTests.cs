using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FieldDesk.Api.Features.Devices;
using FieldDesk.Api.Features.Seeding;
using FieldDesk.Api.Features.Tickets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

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
    public async Task Only_seeding_with_reset_devices_restores_a_device_that_was_reset()
    {
        await PostgresFixture.SeedAsync(_database);
        var original = await GetDevicesAsync();
        var device = original.Single(d => d.Serial == AgentTestHost.ResettableSerial);
        await using (var api = new ApiFactory(_database))
        {
            var gateway = api.Services.GetRequiredService<IDeviceGateway>();
            await gateway.ResetAsync(device.Id, Guid.NewGuid(), Cancel);
        }

        var afterReset = await GetDevicesAsync();
        Assert.NotEqual(original, afterReset);

        await PostgresFixture.SeedAsync(_database);
        Assert.Equal(afterReset, await GetDevicesAsync());

        await PostgresFixture.SeedAsync(_database, resetDevices: true);
        // Every column, including the ID, because tickets and proposals point to it.
        Assert.Equal(original, await GetDevicesAsync());
        await AssertCountsAsync(tickets: 10, messages: 10);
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

    [Fact]
    public async Task Seeding_skips_cases_without_a_customer_email_and_logs_only_how_many()
    {
        var cases = JsonNode.Parse(await File.ReadAllTextAsync(CasesPath, Cancel))!.AsArray();
        var skipped = cases.Single(c => (string?)c!["input"]!["subject"] == "Van 14 dead?")!;
        skipped["input"]!.AsObject().Remove("customer_email");

        var casesPath = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(casesPath, cases.ToJsonString(), Cancel);
            var logger = new RecordingLogger();

            await PostgresFixture.SeedAsync(_database, casesPath, logger);

            await AssertCountsAsync(tickets: 9, messages: 9);
            await using var db = PostgresFixture.CreateContext(_database);
            Assert.False(await db.Tickets.AnyAsync(t => t.Subject == "Van 14 dead?", Cancel));

            var log = Assert.Single(logger.Messages);
            Assert.EndsWith("no customer email: 1", log);
            Assert.DoesNotContain((string)skipped["id"]!, log);
            Assert.DoesNotContain("Van 14", log);
        }
        finally
        {
            File.Delete(casesPath);
        }
    }

    [Fact]
    public async Task Seeding_still_fails_on_an_unknown_serial_in_a_case_without_a_customer_email()
    {
        var casesPath = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(
                casesPath,
                """[{"id":"x","input":{"subject":"Hi","body":"Text","device_serial":"TPX2-99999"}}]""",
                Cancel);

            var exception = await Assert.ThrowsAsync<SeedException>(() =>
                PostgresFixture.SeedAsync(_database, casesPath));

            Assert.Contains("TPX2-99999", exception.Message);
        }
        finally
        {
            File.Delete(casesPath);
        }
    }

    private sealed class RecordingLogger : ILogger<DatabaseSeeder>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    private async Task<List<(Guid Id, string Serial, string Row)>> GetDevicesAsync()
    {
        await using var db = PostgresFixture.CreateContext(_database);
        var devices = await db.Devices.AsNoTracking().OrderBy(d => d.Serial).ToListAsync(Cancel);
        return devices.Select(d => (d.Id, d.Serial, JsonSerializer.Serialize(d))).ToList();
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
