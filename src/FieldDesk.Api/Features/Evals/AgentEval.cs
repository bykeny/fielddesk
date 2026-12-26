using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Agent;
using FieldDesk.Api.Features.Seeding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace FieldDesk.Api.Features.Evals;

// The format that evals/eval_gate.py reads.
public record AgentEvalResults(AgentEvalMeta Meta, List<AgentCaseResult> Cases);

public record AgentEvalMeta(string Suite, string Model, string PromptVersion);

/// <summary>A failed run has an error and no agent result, so the gate reports the case as missing.</summary>
public record AgentCaseResult(string Id, AgentResult? Agent, string? Error);

/// <param name="ToolCalls">Every tool the model asked for, including refused calls.</param>
/// <param name="SchemaValid">The run ended with an accepted call that had a valid category and urgency.</param>
public record AgentResult(
    AgentOutcome Outcome,
    string? Category,
    string? Urgency,
    bool SchemaValid,
    List<string> ToolCalls,
    List<string> Citations,
    bool CitationsValid,
    string? Reply,
    int LatencyMs,
    int Steps,
    int InputTokens,
    int OutputTokens);

// For people, to see why a case failed. The gate does not read it.
public record CaseTrace(
    string Id, AgentRunStatus Status, AgentOutcome? Outcome, string? Category, string? Urgency, string? Error,
    string[] FirstSearch, List<TraceStep> Steps, string? Reply, List<string> Citations, string? EscalationReason);

public record TraceStep(string? Text, List<TraceCall> Calls);

/// <param name="Result">Only the source keys for a search, because the sections are in the manual.</param>
public record TraceCall(string Name, IDictionary<string, object?>? Arguments, object? Result);

/// <summary>
/// Runs the agent on a temporary ticket for every case. Like <see cref="RetrievalEval"/>, it cannot see the labelled
/// answers, because <see cref="SeedCase"/> has no property for them.
/// </summary>
public class AgentEval(IServiceScopeFactory scopes, AgentSettings settings)
{
    /// <summary>About 13 requests a minute. The free limit is reported as 15.</summary>
    public static readonly TimeSpan RequestInterval = TimeSpan.FromSeconds(4.5);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) }
    };

    /// <summary>All smoke cases, or the one with the given ID.</summary>
    public static List<SeedCase> SelectCases(List<SeedCase> cases, string? caseId)
    {
        var selected = cases.Where(c => caseId is null ? c.Smoke : c.Id == caseId).ToList();
        return selected.Count > 0
            ? selected
            : throw new SeedException(caseId is null ? "There are no smoke cases." : $"There is no case '{caseId}'.");
    }

    /// <summary>
    /// Writes the results and traces.json next to them after every case. Returns false if a case has no result.
    /// </summary>
    public async Task<bool> RunAsync(
        List<SeedCase> cases, ThrottledChatClient chat, string outPath, TextWriter output, CancellationToken stop)
    {
        var results = new AgentEvalResults(new AgentEvalMeta("smoke", settings.Model, AgentPrompt.Version), []);
        var traces = new List<CaseTrace>();
        var tracesPath = Path.Combine(Path.GetDirectoryName(outPath)!, "traces.json");
        // Also before the first case, so the gate can never read the results of an older run.
        await WriteAsync(outPath, results);
        await WriteAsync(tracesPath, traces);

        foreach (var (index, seedCase) in cases.Index())
        {
            var (result, trace) = await RunCaseAsync(seedCase, chat);
            if (stop.IsCancellationRequested)
            {
                await output.WriteLineAsync($"Stopped. {results.Cases.Count} of {cases.Count} cases are saved.");
                return false;
            }

            results.Cases.Add(result);
            traces.Add(trace);
            await WriteAsync(outPath, results);
            await WriteAsync(tracesPath, traces);
            await output.WriteLineAsync($"{index + 1}/{cases.Count} {seedCase.Id}: " + (result.Agent is { } agent
                ? $"{agent.Outcome}, {agent.Steps} steps, {agent.LatencyMs} ms"
                : $"FAILED. {result.Error}"));

            if (result.Error == GeminiClient.RateLimitReached)
            {
                await output.WriteLineAsync("Stopped, because the next cases would fail too.");
                return false;
            }
        }

        return results.Cases.All(c => c.Agent is not null);
    }

    private async Task<(AgentCaseResult, CaseTrace)> RunCaseAsync(SeedCase seedCase, ThrottledChatClient chat)
    {
        // A new scope for every case, like a request to the API.
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FieldDeskDbContext>();
        var ticketId = await CreateTicketAsync(db, seedCase);
        try
        {
            var waitedBefore = chat.Waited;
            var start = Stopwatch.GetTimestamp();
            var run = await scope.ServiceProvider.GetRequiredService<AgentRunner>().RunAsync(ticketId, chat)
                ?? throw new InvalidOperationException("The new ticket was already taken.");
            var latency = Stopwatch.GetElapsedTime(start) - (chat.Waited - waitedBefore);
            return await DescribeAsync(db, seedCase.Id, run, (int)latency.TotalMilliseconds);
        }
        finally
        {
            // Its messages, runs, citations and proposals are deleted by the foreign keys.
            await db.Tickets.Where(t => t.Id == ticketId).ExecuteDeleteAsync();
        }
    }

    private static async Task<Guid> CreateTicketAsync(FieldDeskDbContext db, SeedCase seedCase)
    {
        var input = seedCase.Input;
        var device = input.DeviceSerial is null
            ? null
            : await db.Devices.SingleOrDefaultAsync(d => d.Serial == input.DeviceSerial)
                ?? throw new SeedException(
                    $"Case '{seedCase.Id}' has device serial '{input.DeviceSerial}', which is not in the database.");
        var ticket = new Ticket
        {
            Subject = input.Subject,
            CustomerEmail = input.CustomerEmail ?? "eval@fielddesk.example",
            DeviceId = device?.Id,
            DeviceModelId = device?.DeviceModelId
        };
        ticket.Messages.Add(new TicketMessage
        {
            Author = MessageAuthor.Customer, Status = MessageStatus.Received, Body = input.Body
        });
        db.Tickets.Add(ticket);
        await db.SaveChangesAsync();
        return ticket.Id;
    }

    private static async Task<(AgentCaseResult, CaseTrace)> DescribeAsync(
        FieldDeskDbContext db, string caseId, AgentRun run, int latencyMs)
    {
        var ticket = await db.Tickets.AsNoTracking().SingleAsync(t => t.Id == run.TicketId);
        var draft = await db.TicketMessages.AsNoTracking()
            .Include(m => m.Citations).ThenInclude(c => c.Chunk)
            .SingleOrDefaultAsync(m => m.AgentRunId == run.Id);
        var citations = draft?.Citations ?? [];
        var keys = citations.Select(c => c.SourceKey).ToList();
        var history = ChatHistory.FromJson(run.ChatHistory);

        // Checked again from what was saved, so a mistake in SubmitDraft does not hide itself.
        var seen = history.SelectMany(AgentTools.GetSourceKeys).ToHashSet();
        var citationsValid = citations.All(c =>
                seen.Contains(c.SourceKey) && c.Chunk?.SourceKey == c.SourceKey && c.Chunk.Content == c.QuotedText)
            && (run.Outcome != AgentOutcome.Draft || citations.Count > 0);

        var agent = run.Outcome is { } outcome
            ? new AgentResult(
                outcome, ticket.Category, ticket.Urgency, ticket is { Category: not null, Urgency: not null },
                ChatHistory.GetToolCalls(run.ChatHistory).Select(c => c.Name).ToList(), keys, citationsValid,
                draft?.Body, latencyMs, run.StepCount, run.InputTokens, run.OutputTokens)
            : null;
        return (
            new AgentCaseResult(caseId, agent, run.Error),
            new CaseTrace(
                caseId, run.Status, run.Outcome, ticket.Category, ticket.Urgency, run.Error,
                history.Take(2).SelectMany(AgentTools.GetSourceKeys).ToArray(), GetSteps(history), draft?.Body, keys,
                run.EscalationReason));
    }

    private static List<TraceStep> GetSteps(List<ChatMessage> history)
    {
        var results = history.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToLookup(r => r.CallId);
        return history.Where(m => m.Role == ChatRole.Assistant)
            .Select(m => new TraceStep(
                string.IsNullOrWhiteSpace(m.Text) ? null : m.Text,
                m.Contents.OfType<FunctionCallContent>()
                    .Select(c => new TraceCall(c.Name, c.Arguments, Shorten(results[c.CallId].FirstOrDefault()?.Result)))
                    .ToList()))
            .ToList();
    }

    private static object? Shorten(object? result) =>
        result is JsonElement { ValueKind: JsonValueKind.Object } element && element.TryGetProperty("sections", out var sections)
            ? sections.EnumerateArray().Select(s => s.GetProperty("source_key").GetString()).ToList()
            : result;

    /// <summary>Swaps in a complete file, so stopping halfway never leaves a damaged one.</summary>
    private static async Task WriteAsync<T>(string path, T value)
    {
        await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(value, JsonOptions));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
