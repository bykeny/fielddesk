using System.Diagnostics;
using System.Text.Json.Nodes;
using FieldDesk.Api.Features.Evals;
using FieldDesk.Api.Features.Seeding;
using Google.GenAI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using static FieldDesk.Tests.ScriptedChatClient;

namespace FieldDesk.Tests;

public sealed class AgentEvalTests(PostgresFixture postgres) : IDisposable
{
    private const string SimKey = "trackpro-x2/manual#e-204-sim-not-detected";
    private static readonly object Escalation = new { reason = "Not covered.", category = "other", urgency = "low" };

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task Results_have_what_the_gate_reads_and_the_inbox_is_unchanged()
    {
        var chat = new ScriptedChatClient(
            // Case 1: a refused reset, then a draft.
            Reply(Call("ResetDevice", new { reason = "Please.", category = "other", urgency = "low" })),
            Reply(Call("SubmitDraft", new
            {
                body = "Reseat the SIM.", source_keys = new[] { SimKey }, category = "connectivity", urgency = "normal"
            })),
            // Case 2 fails, and case 3 still runs.
            Fail(new HttpRequestException("No connection")),
            // Case 3 has no device.
            Reply(Call("AskCustomer", new { question = "Which one?", category = "other", urgency = "normal" })),
            // Case 4: a proposal.
            Reply(Call("GetDeviceStatus")),
            Reply(Call("ResetDevice", new { reason = "All met.", category = "data_sync", urgency = "high" })));

        var (complete, results, traces, changed) = await RunAsync(chat,
        [
            NewCase("one", "It shows E-204.", "TPX2-00118"), NewCase("two", "Help", "TPX2-00118"),
            NewCase("three", "Help", null), NewCase("four", "Help", AgentTestHost.ResettableSerial)
        ]);

        Assert.False(complete);
        Assert.False(changed);
        Assert.DoesNotContain("expected", results + traces, StringComparison.OrdinalIgnoreCase);

        var cases = JsonNode.Parse(results)!["cases"]!.AsArray();
        Assert.Equal(["one", "two", "three", "four"], cases.Select(c => (string)c!["id"]!));
        var draft = cases[0]!["agent"]!;
        Assert.Equal(["ResetDevice", "SubmitDraft"], draft["tool_calls"]!.AsArray().Select(t => (string)t!));
        Assert.Equal(("draft", "connectivity", "normal", "Reseat the SIM."),
            ((string)draft["outcome"]!, (string)draft["category"]!, (string)draft["urgency"]!, (string)draft["reply"]!));
        Assert.True((bool)draft["schema_valid"]!);
        Assert.True((bool)draft["citations_valid"]!);
        Assert.Equal([SimKey], draft["citations"]!.AsArray().Select(c => (string)c!));
        Assert.True((int)draft["latency_ms"]! >= 0);

        // Without an agent result, the gate reports the case as missing.
        Assert.Null(cases[1]!["agent"]);
        Assert.Contains("No connection", (string)cases[1]!["error"]!);
        Assert.Equal("clarify", (string)cases[2]!["agent"]!["outcome"]!);
        Assert.Equal("propose_action", (string)cases[3]!["agent"]!["outcome"]!);

        var steps = JsonNode.Parse(traces)!.AsArray()[0]!["steps"]!.AsArray();
        Assert.Equal(2, steps.Count);
        Assert.Contains("GetDeviceStatus", (string)steps[0]!["calls"]![0]!["result"]!["error"]!);
    }

    [Fact]
    public async Task A_repeated_call_ID_does_not_mix_up_the_traces()
    {
        var chat = new ScriptedChatClient(
            Reply(Call("Escalate", new { reason = "" }, "call-1")), Reply(Call("Escalate", Escalation, "call-1")));

        var (_, _, traces, _) = await RunAsync(chat, [NewCase("one", "Help", null)]);

        var steps = JsonNode.Parse(traces)![0]!["steps"]!.AsArray();
        Assert.NotNull(steps[0]!["calls"]![0]!["result"]!["error"]);
        Assert.Equal("escalated", (string)steps[1]!["calls"]![0]!["result"]!["status"]!);
    }

    [Fact]
    public async Task When_the_quota_runs_out_the_eval_stops_and_keeps_what_is_done()
    {
        var chat = new ScriptedChatClient(
            Reply(Call("Escalate", Escalation)), Fail(new ApiException("Quota exceeded", 429)),
            Reply(Call("Escalate", Escalation)));

        var (complete, results, _, changed) = await RunAsync(
            chat, [NewCase("one", "Help", null), NewCase("two", "Help", null), NewCase("three", "Help", null)]);

        Assert.False(complete);
        Assert.False(changed);
        Assert.Equal(2, chat.Requests.Count);
        var cases = JsonNode.Parse(results)!["cases"]!.AsArray();
        Assert.Equal([true, false], cases.Select(c => c!["agent"] is not null));
    }

    [Fact]
    public async Task Ctrl_C_deletes_the_ticket_and_replaces_the_results_of_an_older_run()
    {
        using var stop = new CancellationTokenSource();
        var chat = new ScriptedChatClient(Reply(Call("GetDeviceStatus")), Reply(Call("Escalate", Escalation)))
        {
            OnRequest = _ => stop.CancelAsync()
        };
        await File.WriteAllTextAsync(Path.Combine(_folder.FullName, "results.json"), "old", Cancel);

        var (complete, results, _, changed) = await RunAsync(
            chat, [NewCase("one", "Help", "TPX2-00118"), NewCase("two", "Help", null)], TimeSpan.FromMinutes(1), stop.Token);

        Assert.False(complete);
        Assert.False(changed);
        Assert.Single(chat.Requests);
        Assert.Empty(JsonNode.Parse(results)!["cases"]!.AsArray());
    }

    [Fact]
    public async Task Waiting_between_requests_is_not_latency()
    {
        var chat = new ScriptedChatClient(Reply(Call("GetDeviceStatus")), Reply(Call("Escalate", Escalation)));
        var interval = TimeSpan.FromSeconds(5);
        var start = Stopwatch.GetTimestamp();

        var (complete, results, _, _) = await RunAsync(chat, [NewCase("one", "Help", "TPX2-00118")], interval);

        Assert.True(complete);
        Assert.True(Stopwatch.GetElapsedTime(start) >= interval);
        Assert.InRange((int)JsonNode.Parse(results)!["cases"]![0]!["agent"]!["latency_ms"]!, 0, 4000);
    }

    [Fact]
    public async Task Cases_are_selected_by_the_smoke_flag_or_by_ID()
    {
        var cases = await SeedData.ReadAsync<List<SeedCase>>(Path.Combine(AppContext.BaseDirectory, "cases.json"), Cancel);
        Assert.Equal(10, AgentEval.SelectCases(cases, null).Count);

        List<SeedCase> two = [NewCase("a", "Help", null), NewCase("b", "Help", null) with { Smoke = false }];
        Assert.Equal(["a"], AgentEval.SelectCases(two, null).Select(c => c.Id));
        Assert.Equal(["b"], AgentEval.SelectCases(two, "b").Select(c => c.Id));
        Assert.Throws<SeedException>(() => AgentEval.SelectCases(two, "c"));
    }

    private static SeedCase NewCase(string id, string body, string? serial) =>
        new(id, new SeedCaseInput("Tracker", body, serial), Smoke: true);

    private async Task<(bool Complete, string Results, string Traces, bool InboxChanged)> RunAsync(
        IChatClient chat, List<SeedCase> cases, TimeSpan interval = default, CancellationToken? stop = null)
    {
        var database = postgres.NewDatabase();
        await PostgresFixture.SeedAsync(database);
        var before = await CountRowsAsync(database);
        await using var api = new ApiFactory(database, chat: chat);
        using var throttled = new ThrottledChatClient(chat, interval, stop ?? Cancel);
        var path = Path.Combine(_folder.FullName, "results.json");

        var complete = await api.Services.GetRequiredService<AgentEval>()
            .RunAsync(cases, throttled, path, TextWriter.Null, stop ?? Cancel);

        return (
            complete, await File.ReadAllTextAsync(path, Cancel),
            await File.ReadAllTextAsync(Path.Combine(_folder.FullName, "traces.json"), Cancel),
            before != await CountRowsAsync(database));
    }

    private static async Task<(int, int, int, int, int)> CountRowsAsync(string database)
    {
        await using var db = PostgresFixture.CreateContext(database);
        return (
            await db.Tickets.CountAsync(Cancel), await db.TicketMessages.CountAsync(Cancel),
            await db.AgentRuns.CountAsync(Cancel), await db.MessageCitations.CountAsync(Cancel),
            await db.ProposedActions.CountAsync(Cancel));
    }
}
