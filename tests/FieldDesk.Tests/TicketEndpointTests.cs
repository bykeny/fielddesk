using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Tickets;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace FieldDesk.Tests;

public sealed class TicketEndpointTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly string _database = postgres.NewDatabase();
    private ApiFactory _api = null!;
    private HttpClient _client = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await PostgresFixture.SeedAsync(_database);
        _api = new ApiFactory(_database);
        _client = _api.CreateClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _api.DisposeAsync();
    }

    [Fact]
    public async Task List_returns_newest_first()
    {
        var list = await GetListAsync("/tickets");

        Assert.Equal((10, 1, 20), (list.TotalCount, list.Page, list.PageSize));
        Assert.Equal(10, list.Items.Count);
        Assert.Equal(list.Items.OrderByDescending(t => t.CreatedAt), list.Items);
        Assert.Equal("E-204 after changing SIM", list.Items[0].Subject);
    }

    [Fact]
    public async Task List_filters_by_status()
    {
        await using (var db = PostgresFixture.CreateContext(_database))
        {
            await db.Tickets.Where(t => t.Subject == "tracker")
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TicketStatus.Resolved), Cancel);
        }

        var resolved = await GetListAsync("/tickets?status=resolved");
        Assert.Equal("tracker", Assert.Single(resolved.Items).Subject);
        Assert.Equal(1, resolved.TotalCount);
        Assert.Equal(9, (await GetListAsync("/tickets?status=New")).TotalCount);
    }

    [Fact]
    public async Task List_filters_by_several_statuses()
    {
        await using (var db = PostgresFixture.CreateContext(_database))
        {
            await SetStatusAsync("tracker", TicketStatus.Escalated);
            await SetStatusAsync("What is E-777?", TicketStatus.DraftReady);
            await SetStatusAsync("Van 14 dead?", TicketStatus.Resolved);

            Task SetStatusAsync(string subject, TicketStatus status) => db.Tickets.Where(t => t.Subject == subject)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, status), Cancel);
        }

        var waiting = await GetListAsync("/tickets?status=DraftReady&status=AwaitingApproval&status=escalated&pageSize=1&page=2");
        Assert.Equal((2, 2), (waiting.TotalCount, waiting.Page));
        Assert.Single(waiting.Items);
        Assert.Equal(2, (await GetListAsync("/tickets?status=Escalated&status=DraftReady&status=Escalated")).Items.Count);
        // Empty means every status, as before.
        Assert.Equal(10, (await GetListAsync("/tickets?status=")).TotalCount);
    }

    [Fact]
    public async Task List_pages_do_not_overlap()
    {
        var all = await GetListAsync("/tickets");
        var first = await GetListAsync("/tickets?page=1&pageSize=4");
        var last = await GetListAsync("/tickets?page=3&pageSize=4");

        Assert.Equal(all.Items.Take(4), first.Items);
        Assert.Equal(all.Items.Skip(8), last.Items);
        Assert.Equal(10, last.TotalCount);
    }

    [Theory]
    [InlineData("pageSize=101")]
    [InlineData("pageSize=0")]
    [InlineData("page=0")]
    [InlineData("page=2147483647")]
    [InlineData("page=abc")]
    [InlineData("status=Nonsense")]
    [InlineData("status=1")]
    [InlineData("status=New&status=Nonsense")]
    [InlineData("status=New,Resolved")]
    [InlineData("status=New%00")]
    public async Task List_rejects_invalid_parameters(string query)
    {
        using var response = await _client.GetAsync($"/tickets?{query}", Cancel);

        AssertProblem(HttpStatusCode.BadRequest, response);
    }

    [Fact]
    public async Task List_reads_a_page_number_with_a_trailing_nul_as_the_number()
    {
        // .NET ignores trailing NULs when it parses a number, so PostgreSQL only ever gets the integer 1.
        using var response = await _client.GetAsync("/tickets?page=1%00", Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var list = await response.Content.ReadFromJsonAsync<TicketListResponse>(ApiFactory.Json, Cancel);
        Assert.Equal(1, list!.Page);
        Assert.Equal(10, list.Items.Count);
    }

    [Fact]
    public async Task List_accepts_the_maximum_page_size() =>
        Assert.Equal(100, (await GetListAsync("/tickets?pageSize=100")).PageSize);

    [Fact]
    public async Task Get_returns_the_message_and_device()
    {
        var list = await GetListAsync("/tickets");
        var id = list.Items.Single(t => t.Subject == "Van 14 dead?").Id;

        var ticket = await _client.GetFromJsonAsync<TicketDetails>($"/tickets/{id}", ApiFactory.Json, Cancel);

        Assert.Equal("TPX2-00257", ticket?.Device?.Serial);
        Assert.Equal("Van 14", ticket?.Device?.Label);
        Assert.Equal("TrackPro X2", ticket?.Device?.Model);
        var message = Assert.Single(ticket!.Messages);
        Assert.Equal(MessageAuthor.Customer, message.Author);
        Assert.StartsWith("Van 14 has been parked since yesterday.", message.Body);
    }

    [Fact]
    public async Task Get_returns_the_operating_values_but_never_the_keys_of_the_gateway()
    {
        var id = (await GetListAsync("/tickets")).Items.Single(t => t.DeviceLabel == "Truck 9").Id;
        const string key = "0f8fad5b-d9cb-469f-a165-70867728950e";
        await using (var db = PostgresFixture.CreateContext(_database))
        {
            // Like SimulatedDeviceGateway after a reset.
            await db.Database.ExecuteSqlAsync(
                $"""
                UPDATE devices SET simulated_status = simulated_status || jsonb_build_object('reset_keys', jsonb_build_array({key}::text))
                WHERE label = 'Truck 9'
                """, Cancel);
        }

        var json = await _client.GetStringAsync($"/tickets/{id}", Cancel);

        var device = JsonSerializer.Deserialize<TicketDetails>(json, ApiFactory.Json)!.Device!;
        Assert.Equal(new DeviceStatus("active", "on", "main", 27.6m, "connected", 2610, 2), device.Status);
        // The time from Devices:AsOf, not the time of the request.
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 7, 0, 0, TimeSpan.Zero), device.AsOf);
        Assert.DoesNotContain(key, json);
        Assert.DoesNotContain("reset_keys", json);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(
            ["mode", "ignition", "powerSource", "supplyVoltage", "network", "unsentRecords", "failedSyncs"],
            document.RootElement.GetProperty("device").GetProperty("status").EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task Get_returns_the_latest_run_or_null()
    {
        var id = (await GetListAsync("/tickets")).Items[0].Id;
        Assert.Null((await _client.GetFromJsonAsync<TicketDetails>($"/tickets/{id}", ApiFactory.Json, Cancel))!.LatestRunId);
        var start = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        AgentRun[] runs = [NewRun(2), NewRun(3), NewRun(1)];
        await using (var db = PostgresFixture.CreateContext(_database))
        {
            db.AgentRuns.AddRange(runs);
            await db.SaveChangesAsync(Cancel);
        }

        var ticket = await _client.GetFromJsonAsync<TicketDetails>($"/tickets/{id}", ApiFactory.Json, Cancel);

        Assert.Equal(runs[1].Id, ticket!.LatestRunId);

        AgentRun NewRun(int minute) => new()
        {
            TicketId = id, Status = AgentRunStatus.Failed, Model = "test-model", PromptVersion = "1",
            StartedAt = start.AddMinutes(minute)
        };
    }

    [Fact]
    public async Task Get_returns_the_heading_of_a_citation_until_the_manual_is_replaced()
    {
        var id = (await GetListAsync("/tickets")).Items[0].Id;
        await using var db = PostgresFixture.CreateContext(_database);
        var chunk = await db.ManualChunks.SingleAsync(c => c.Heading == "E-204: SIM not detected", Cancel);
        var message = new TicketMessage { TicketId = id, Author = MessageAuthor.Ai, Status = MessageStatus.Draft, Body = "Text" };
        message.Citations.Add(new MessageCitation { ChunkId = chunk.Id, SourceKey = chunk.SourceKey, QuotedText = chunk.Content });
        db.TicketMessages.Add(message);
        await db.SaveChangesAsync(Cancel);

        Assert.Equal(new CitationDto(chunk.SourceKey, chunk.Heading, chunk.Content), await GetCitationAsync());
        await db.ManualChunks.ExecuteDeleteAsync(Cancel);
        Assert.Equal(new CitationDto(chunk.SourceKey, null, chunk.Content), await GetCitationAsync());

        async Task<CitationDto> GetCitationAsync() =>
            (await _client.GetFromJsonAsync<TicketDetails>($"/tickets/{id}", ApiFactory.Json, Cancel))!
                .Messages.Single(m => m.Author == MessageAuthor.Ai).Citations.Single();
    }

    [Fact]
    public async Task Get_returns_messages_in_order()
    {
        var id = (await GetListAsync("/tickets")).Items[0].Id;
        await using (var db = PostgresFixture.CreateContext(_database))
        {
            var start = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
            // Inserted newest first, so the insert order cannot make this pass by luck.
            foreach (var minute in new[] { 2, 1 })
            {
                db.TicketMessages.Add(new TicketMessage
                {
                    TicketId = id,
                    Author = MessageAuthor.Agent,
                    Status = MessageStatus.Sent,
                    Body = $"Reply {minute}",
                    CreatedAt = start.AddMinutes(minute)
                });
                await db.SaveChangesAsync(Cancel);
            }
        }

        var ticket = await _client.GetFromJsonAsync<TicketDetails>($"/tickets/{id}", ApiFactory.Json, Cancel);

        Assert.Equal(["Reply 1", "Reply 2"], ticket!.Messages.Skip(1).Select(m => m.Body));
    }

    [Fact]
    public async Task Get_returns_404_for_an_unknown_id()
    {
        using var response = await _client.GetAsync($"/tickets/{Guid.NewGuid()}", Cancel);

        AssertProblem(HttpStatusCode.NotFound, response);
    }

    [Fact]
    public async Task Create_returns_201_and_the_new_ticket()
    {
        var request = new CreateTicketRequest("No GPS", "Van 3 has no position.", "a@b.example", "TPX2-00118");

        using var response = await _client.PostAsJsonAsync("/tickets", request, Cancel);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<TicketDetails>(ApiFactory.Json, Cancel);
        Assert.Equal($"/tickets/{created!.Id}", response.Headers.Location?.ToString());
        Assert.Equal("No GPS", created.Subject);
        Assert.Equal(TicketStatus.New, created.Status);
        Assert.Equal("TPX2-00118", created.Device?.Serial);
        Assert.Equal("Van 3 has no position.", Assert.Single(created.Messages).Body);
        Assert.Equal(created.Id, (await GetListAsync("/tickets")).Items[0].Id);

        await using var db = PostgresFixture.CreateContext(_database);
        Assert.NotNull((await db.Tickets.SingleAsync(t => t.Id == created.Id, Cancel)).DeviceModelId);
    }

    [Theory]
    [InlineData("""{"subject":"Hi","body":"","customerEmail":"a@b.example"}""")]
    [InlineData("""{"subject":"Hi","body":"   ","customerEmail":"a@b.example"}""")]
    [InlineData("""{"subject":"Hi","customerEmail":"a@b.example"}""")]
    [InlineData("""{"subject":"Hi","body":"Text","customerEmail":"not-an-email"}""")]
    [InlineData("""{"subject":"Hi","body":"Text","customerEmail":"a@b.example","deviceSerial":"TPX2-99999"}""")]
    [InlineData("{ not json")]
    [InlineData("")]
    public async Task Create_rejects_invalid_input(string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");

        using var response = await _client.PostAsync("/tickets", content, Cancel);

        AssertProblem(HttpStatusCode.BadRequest, response);
        Assert.Equal(10, (await GetListAsync("/tickets")).TotalCount);
    }

    [Theory]
    [InlineData("Subject", """{"subject":"H\u0000i","body":"Text","customerEmail":"a@b.example"}""")]
    [InlineData("Body", """{"subject":"Hi","body":"Te\u0000xt","customerEmail":"a@b.example"}""")]
    [InlineData("CustomerEmail", """{"subject":"Hi","body":"Text","customerEmail":"a\u0000@b.example"}""")]
    [InlineData("DeviceSerial", """{"subject":"Hi","body":"Text","customerEmail":"a@b.example","deviceSerial":"TPX2-00118\u0000"}""")]
    public async Task Create_rejects_nul_characters(string field, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");

        using var response = await _client.PostAsync("/tickets", content, Cancel);

        AssertProblem(HttpStatusCode.BadRequest, response);
        var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(Cancel);
        Assert.Equal([$"The {field} field must not contain NUL characters."], Assert.Single(problem!.Errors).Value);
        Assert.Equal(10, (await GetListAsync("/tickets")).TotalCount);
    }

    private async Task<TicketListResponse> GetListAsync(string url) =>
        (await _client.GetFromJsonAsync<TicketListResponse>(url, ApiFactory.Json, Cancel))!;

    private static void AssertProblem(HttpStatusCode expected, HttpResponseMessage response)
    {
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
