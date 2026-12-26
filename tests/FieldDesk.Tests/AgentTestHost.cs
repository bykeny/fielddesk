using System.Net;
using System.Net.Http.Json;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Agent;
using FieldDesk.Api.Features.Tickets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;

namespace FieldDesk.Tests;

/// <summary>A seeded database, the real API and one new ticket.</summary>
public sealed class AgentTestHost : IAsyncDisposable
{
    public const string ResettableSerial = "TPX2-00345";
    public const string OtherSerial = "TPX2-00118";
    public const string CustomerEmail = "driver@customer.example";

    private readonly ApiFactory _api;

    private AgentTestHost(string database, ApiFactory api, HttpClient client, Guid ticketId) =>
        (Database, _api, Client, TicketId) = (database, api, client, ticketId);

    public string Database { get; }
    public HttpClient Client { get; }
    public Guid TicketId { get; }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public static async Task<AgentTestHost> StartAsync(
        PostgresFixture postgres, IChatClient? chat, string? serial,
        string subject = "Help", string body = "The tracker shows a code.",
        IInterceptor? interceptor = null)
    {
        var database = postgres.NewDatabase();
        await PostgresFixture.SeedAsync(database);
        var api = new ApiFactory(database, chat: chat, interceptor: interceptor);
        var client = api.CreateClient();
        var created = await client.PostAsJsonAsync(
            "/tickets", new CreateTicketRequest(subject, body, CustomerEmail, serial), Cancel);
        var ticket = await created.Content.ReadFromJsonAsync<TicketDetails>(ApiFactory.Json, Cancel);
        return new AgentTestHost(database, api, client, ticket!.Id);
    }

    public Task<HttpResponseMessage> PostRunAsync(Guid? ticketId = null) =>
        Client.PostAsync($"/tickets/{ticketId ?? TicketId}/agent-runs", null, Cancel);

    /// <summary>Runs the agent and returns the run from the database.</summary>
    public async Task<AgentRun> RunAsync()
    {
        using var response = await PostRunAsync();
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<AgentRunDetails>(ApiFactory.Json, Cancel);
        await using var db = PostgresFixture.CreateContext(Database);
        return await db.AgentRuns.Include(r => r.Ticket).AsNoTracking().SingleAsync(r => r.Id == body!.Id, Cancel);
    }

    public async Task<T> GetAsync<T>(string url) =>
        (await Client.GetFromJsonAsync<T>(url, ApiFactory.Json, Cancel))!;

    public async Task<List<TicketMessage>> GetAiMessagesAsync()
    {
        await using var db = PostgresFixture.CreateContext(Database);
        return await db.TicketMessages.AsNoTracking().Include(m => m.Citations)
            .Where(m => m.Author == MessageAuthor.Ai).ToListAsync(Cancel);
    }

    public async Task<List<ProposedAction>> GetProposalsAsync()
    {
        await using var db = PostgresFixture.CreateContext(Database);
        return await db.ProposedActions.AsNoTracking().ToListAsync(Cancel);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _api.DisposeAsync();
    }
}
