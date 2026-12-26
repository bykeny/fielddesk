using System.Net;
using System.Net.Http.Json;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Agent;
using FieldDesk.Api.Features.Devices;
using FieldDesk.Api.Features.Tickets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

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
        IInterceptor? interceptor = null, IDeviceGateway? gateway = null)
    {
        var database = postgres.NewDatabase();
        await PostgresFixture.SeedAsync(database);
        var api = new ApiFactory(database, chat: chat, interceptor: interceptor, gateway: gateway);
        var client = api.CreateClient();
        var created = await client.PostAsJsonAsync(
            "/tickets", new CreateTicketRequest(subject, body, CustomerEmail, serial), Cancel);
        var ticket = await created.Content.ReadFromJsonAsync<TicketDetails>(ApiFactory.Json, Cancel);
        return new AgentTestHost(database, api, client, ticket!.Id);
    }

    /// <summary>Runs the agent until it waits for approval. The script is for the time after the decision.</summary>
    public static async Task<(AgentTestHost Host, ScriptedChatClient Chat, ProposedAction Proposal)> StartPausedAsync(
        PostgresFixture postgres, IDeviceGateway? gateway, params Func<ChatResponse>[] script)
    {
        var chat = new ScriptedChatClient(
        [
            ScriptedChatClient.Reply(ScriptedChatClient.Call("GetDeviceStatus")),
            ScriptedChatClient.Reply(ScriptedChatClient.Call(
                "ResetDevice", new { reason = "All met.", category = "data_sync", urgency = "high" })),
            .. script
        ]);
        // The subject puts the E-512 section into the first search, so a draft can cite it.
        var host = await StartAsync(postgres, chat, ResettableSerial, subject: "E-512", gateway: gateway);
        Assert.Equal(AgentRunStatus.AwaitingApproval, (await host.RunAsync()).Status);
        return (host, chat, (await host.GetProposalsAsync()).Single());
    }

    /// <summary>A second API on the same database, which runs the startup recovery.</summary>
    public static AgentTestHost Restart(AgentTestHost host, IChatClient? chat, IDeviceGateway gateway)
    {
        var api = new ApiFactory(host.Database, chat: chat, gateway: gateway);
        return new AgentTestHost(host.Database, api, api.CreateClient(), host.TicketId);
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

    public Task<HttpResponseMessage> PostApproveAsync(Guid proposalId, CancellationToken? cancel = null) =>
        Client.PostAsJsonAsync(
            $"/proposed-actions/{proposalId}/approve", new { customerAcceptedDataLoss = true }, cancel ?? Cancel);

    public Task<HttpResponseMessage> PostRejectAsync(Guid proposalId, string note = "Not now.") =>
        Client.PostAsJsonAsync($"/proposed-actions/{proposalId}/reject", new { note }, Cancel);

    /// <summary>Decides in a new scope, like a request to the API.</summary>
    public async Task<DecisionResult> DecideAsync(Func<ProposalDecisions, IChatClient, Task<DecisionResult>> decide)
    {
        await using var scope = _api.Services.CreateAsyncScope();
        return await decide(
            scope.ServiceProvider.GetRequiredService<ProposalDecisions>(),
            scope.ServiceProvider.GetRequiredService<IChatClient>());
    }

    public Task<DecisionResult> ApproveAsync(Guid proposalId, string? note = null) =>
        DecideAsync((decisions, chat) => decisions.ApproveAsync(proposalId, note, chat));

    public Task<DecisionResult> RejectAsync(Guid proposalId, string note = "Not now.") =>
        DecideAsync((decisions, chat) => decisions.RejectAsync(proposalId, note, chat));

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
