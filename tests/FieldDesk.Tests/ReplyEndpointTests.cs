using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Tickets;
using Microsoft.EntityFrameworkCore;

namespace FieldDesk.Tests;

/// <summary>Sending and rejecting drafts, and replies from people. No model is needed: the drafts are test rows.</summary>
public sealed class ReplyEndpointTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string DraftText = "Do not swap the SIM. Restart the tracker.";
    private AgentTestHost _host = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _host = await AgentTestHost.StartAsync(postgres, chat: null, AgentTestHost.OtherSerial);

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Theory]
    [InlineData(true, null, TicketStatus.Resolved)]
    [InlineData(false, null, TicketStatus.AwaitingCustomer)]
    [InlineData(true, "Restart the tracker first.", TicketStatus.Resolved)]
    [InlineData(false, "Which light blinks?", TicketStatus.AwaitingCustomer)]
    // The same text is not an edit.
    [InlineData(true, DraftText, TicketStatus.Resolved)]
    public async Task Send_marks_the_draft_as_sent(bool withCitation, string? edited, TicketStatus expected)
    {
        var id = await AddDraftAsync(withCitation);
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);

        using var response = edited is null
            ? await _host.Client.PostAsync($"/messages/{id}/send", null, Cancel)
            : await _host.Client.PostAsJsonAsync($"/messages/{id}/send", new { body = edited, decidedBy = "Somebody" }, Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var ticket = (await response.Content.ReadFromJsonAsync<TicketDetails>(ApiFactory.Json, Cancel))!;
        var message = ticket.Messages.Single(m => m.Id == id);
        Assert.Equal((expected, MessageStatus.Sent, MessageAuthor.Ai), (ticket.Status, message.Status, message.Author));
        Assert.Equal(edited ?? DraftText, message.Body);
        Assert.Equal(edited is null or DraftText ? null : DraftText, message.AiBody);
        Assert.Equal("Support agent", message.DecidedBy);
        Assert.InRange(message.DecidedAt!.Value, before, DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.Equal(withCitation ? 1 : 0, message.Citations.Count);
        await AssertSavedAsync(ticket);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("""{"body":null}""")]
    public async Task Send_without_a_text_sends_the_draft_as_it_is(string json)
    {
        var id = await AddDraftAsync();

        using var response = await PostAsync($"/messages/{id}/send", json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var message = (await GetTicketAsync()).Messages.Single(m => m.Id == id);
        Assert.Equal((DraftText, null, MessageStatus.Sent), (message.Body, message.AiBody, message.Status));
    }

    [Fact]
    public async Task Reject_escalates_the_ticket_and_a_person_can_reply()
    {
        var id = await AddDraftAsync();

        using var rejected = await _host.Client.PostAsync($"/messages/{id}/reject", null, Cancel);

        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        var ticket = (await rejected.Content.ReadFromJsonAsync<TicketDetails>(ApiFactory.Json, Cancel))!;
        var message = ticket.Messages.Single(m => m.Id == id);
        Assert.Equal(TicketStatus.Escalated, ticket.Status);
        Assert.Equal(
            (MessageStatus.Rejected, DraftText, null, "Support agent"),
            (message.Status, message.Body, message.AiBody, message.DecidedBy));
        Assert.NotNull(message.DecidedAt);
        await AssertSavedAsync(ticket);

        using var replied = await _host.Client.PostAsJsonAsync(
            $"/tickets/{_host.TicketId}/replies", new { body = "We will call you." }, Cancel);

        Assert.Equal(HttpStatusCode.OK, replied.StatusCode);
        ticket = (await replied.Content.ReadFromJsonAsync<TicketDetails>(ApiFactory.Json, Cancel))!;
        var reply = ticket.Messages[^1];
        Assert.Equal(TicketStatus.Resolved, ticket.Status);
        Assert.Equal(
            (MessageAuthor.Agent, MessageStatus.Sent, "We will call you.", "Support agent"),
            (reply.Author, reply.Status, reply.Body, reply.DecidedBy));
        Assert.NotNull(reply.DecidedAt);
        await AssertSavedAsync(ticket);
    }

    [Theory]
    [InlineData("send", "send")]
    [InlineData("send", "reject")]
    [InlineData("reject", "reject")]
    public async Task Two_simultaneous_decisions_on_a_draft_give_one_200_and_one_409(string first, string second)
    {
        var id = await AddDraftAsync();

        var responses = await RaceAsync(
            () => _host.Client.PostAsync($"/messages/{id}/{first}", null, Cancel),
            () => _host.Client.PostAsync($"/messages/{id}/{second}", null, Cancel));

        var winner = responses[0].StatusCode == HttpStatusCode.OK ? first : second;
        var ticket = await GetTicketAsync();
        Assert.Equal(
            winner == "send" ? (TicketStatus.Resolved, MessageStatus.Sent) : (TicketStatus.Escalated, MessageStatus.Rejected),
            (ticket.Status, ticket.Messages.Single(m => m.Id == id).Status));
    }

    [Fact]
    public async Task Two_simultaneous_replies_give_one_200_and_one_409()
    {
        await SetStatusAsync(TicketStatus.Escalated);

        await RaceAsync(() => ReplyAsync("One"), () => ReplyAsync("Two"));

        var ticket = await GetTicketAsync();
        Assert.Equal(TicketStatus.Resolved, ticket.Status);
        Assert.Single(ticket.Messages, m => m.Author == MessageAuthor.Agent);
    }

    [Theory]
    [InlineData(MessageAuthor.Customer, MessageStatus.Received)]
    [InlineData(MessageAuthor.Agent, MessageStatus.Sent)]
    [InlineData(MessageAuthor.Ai, MessageStatus.Sent)]
    [InlineData(MessageAuthor.Ai, MessageStatus.Rejected)]
    // Not possible today, but the author must count too.
    [InlineData(MessageAuthor.Agent, MessageStatus.Draft)]
    public async Task Only_an_open_ai_draft_can_be_decided(MessageAuthor author, MessageStatus status)
    {
        var id = await AddDraftAsync(author: author, status: status);

        await AssertRefusedAsync($"/messages/{id}/send", $"/messages/{id}/reject");
    }

    [Theory]
    [InlineData(TicketStatus.New)]
    [InlineData(TicketStatus.Processing)]
    [InlineData(TicketStatus.AwaitingApproval)]
    [InlineData(TicketStatus.AwaitingCustomer)]
    [InlineData(TicketStatus.DraftReady)]
    [InlineData(TicketStatus.Escalated)]
    [InlineData(TicketStatus.Resolved)]
    public async Task Each_endpoint_refuses_the_wrong_ticket_status(TicketStatus status)
    {
        var id = await AddDraftAsync();
        await SetStatusAsync(status);
        List<string> urls = [];
        if (status != TicketStatus.DraftReady)
        {
            urls.AddRange([$"/messages/{id}/send", $"/messages/{id}/reject"]);
        }

        if (status != TicketStatus.Escalated)
        {
            urls.Add($"/tickets/{_host.TicketId}/replies");
        }

        await AssertRefusedAsync([.. urls]);
    }

    [Fact]
    public async Task Invalid_text_is_refused_and_changes_nothing()
    {
        var id = await AddDraftAsync();
        var send = $"/messages/{id}/send";
        var reply = $"/tickets/{_host.TicketId}/replies";
        var tooLong = JsonSerializer.Serialize(new { body = new string('x', 10_001) });
        string[] invalid = ["""{"body":""}""", """{"body":" \n "}""", """{"body":"a\u0000b"}""", tooLong, """{"body":5}""", "{ no"];

        await AssertAllAsync(send, invalid);
        await SetStatusAsync(TicketStatus.Escalated);
        await AssertAllAsync(reply, [.. invalid, "", "{}", """{"body":null}"""]);

        async Task AssertAllAsync(string url, string[] bodies)
        {
            var before = await GetTicketJsonAsync();
            foreach (var body in bodies)
            {
                using var response = await PostAsync(url, body);
                Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{url} {body}: {response.StatusCode}");
                Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            }

            Assert.Equal(before, await GetTicketJsonAsync());
        }
    }

    [Fact]
    public async Task A_text_of_10000_characters_is_accepted()
    {
        var text = new string('x', 10_000);
        var id = await AddDraftAsync();

        using var response = await _host.Client.PostAsJsonAsync($"/messages/{id}/send", new { body = text }, Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(text, (await GetTicketAsync()).Messages.Single(m => m.Id == id).Body);
    }

    [Fact]
    public async Task An_unknown_id_gives_404()
    {
        foreach (var url in new[] { $"/messages/{Guid.NewGuid()}/send", $"/messages/{Guid.NewGuid()}/reject", $"/tickets/{Guid.NewGuid()}/replies" })
        {
            using var response = await PostAsync(url, """{"body":"Text"}""");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }
    }

    private async Task<Guid> AddDraftAsync(
        bool withCitation = true, MessageAuthor author = MessageAuthor.Ai, MessageStatus status = MessageStatus.Draft)
    {
        await using var db = PostgresFixture.CreateContext(_host.Database);
        var message = new TicketMessage { TicketId = _host.TicketId, Author = author, Status = status, Body = DraftText };
        if (withCitation)
        {
            message.Citations.Add(new MessageCitation { SourceKey = "a#b", QuotedText = "Restart the tracker." });
        }

        db.TicketMessages.Add(message);
        await db.SaveChangesAsync(Cancel);
        await SetStatusAsync(TicketStatus.DraftReady);
        return message.Id;
    }

    private async Task SetStatusAsync(TicketStatus status)
    {
        await using var db = PostgresFixture.CreateContext(_host.Database);
        await db.Tickets.Where(t => t.Id == _host.TicketId)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, status), Cancel);
    }

    /// <summary>
    /// Holds a lock on the ticket and message until both requests wait for it, so they really overlap. Without this, one
    /// could finish before the other starts.
    /// </summary>
    private async Task<HttpResponseMessage[]> RaceAsync(
        Func<Task<HttpResponseMessage>> first, Func<Task<HttpResponseMessage>> second)
    {
        await using var db = PostgresFixture.CreateContext(_host.Database);
        await using var transaction = await db.Database.BeginTransactionAsync(Cancel);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM ticket_messages WHERE ticket_id = {_host.TicketId} FOR UPDATE", Cancel);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM tickets WHERE id = {_host.TicketId} FOR UPDATE", Cancel);
        var requests = new[] { first(), second() };
        // Outside of the transaction, because inside it PostgreSQL would show the same activity at every look.
        await using var monitor = PostgresFixture.CreateContext(_host.Database);
        var waiting = 0;
        for (var i = 0; i < 100 && waiting < 2; i++)
        {
            await Task.Delay(50, Cancel);
            waiting = await monitor.Database.SqlQuery<int>(
                $"""
                SELECT count(*)::int AS "Value" FROM pg_stat_activity
                WHERE datname = current_database() AND wait_event_type = 'Lock'
                """).SingleAsync(Cancel);
        }

        Assert.Equal(2, waiting);
        await transaction.CommitAsync(Cancel);
        var responses = await Task.WhenAll(requests);
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        return responses;
    }

    private async Task AssertRefusedAsync(params string[] urls)
    {
        var before = await GetTicketJsonAsync();
        foreach (var url in urls)
        {
            using var response = await PostAsync(url, """{"body":"Text"}""");
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{url}: {response.StatusCode}");
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }

        Assert.Equal(before, await GetTicketJsonAsync());
    }

    private async Task<HttpResponseMessage> PostAsync(string url, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await _host.Client.PostAsync(url, content, Cancel);
    }

    private Task<HttpResponseMessage> ReplyAsync(string body) =>
        _host.Client.PostAsJsonAsync($"/tickets/{_host.TicketId}/replies", new { body }, Cancel);

    private Task<TicketDetails> GetTicketAsync() => _host.GetAsync<TicketDetails>($"/tickets/{_host.TicketId}");

    private Task<string> GetTicketJsonAsync() => _host.Client.GetStringAsync($"/tickets/{_host.TicketId}", Cancel);

    /// <summary>The response must show what was saved.</summary>
    private async Task AssertSavedAsync(TicketDetails returned) =>
        Assert.Equal(JsonSerializer.Serialize(returned, ApiFactory.Json), await GetTicketJsonAsync());
}
