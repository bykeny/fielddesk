using System.Text.Json;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Knowledge;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace FieldDesk.Api.Features.Agent;

/// <summary>
/// Runs the tools that the model asks for. Changes to the run and the ticket are only made on the entities: the caller
/// saves them together with the history. Tools always use the ticket's own device.
/// </summary>
public class AgentTools(FieldDeskDbContext db, HybridSearch search, AgentSettings settings)
{
    private const string SourceKeysProperty = "source_keys";
    private static readonly TimeSpan ProposalLifetime = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    /// <summary>Shown to the model, so that it can correct its call.</summary>
    private sealed class ToolException(string message) : Exception(message);

    /// <summary>The part of devices.simulated_status that the reset rules need.</summary>
    private sealed record DeviceState(string? Mode, string? Network, string? PowerSource, int? FailedSyncs);

    /// <summary>Searches for the ticket's device model. The message remembers which sections the model has seen.</summary>
    public async Task<List<SearchResult>> SearchAsync(
        Ticket ticket, string query, ChatMessage message, CancellationToken cancellationToken)
    {
        var sections = await search.SearchAsync(query, ticket.DeviceModelId!.Value, cancellationToken);
        var known = GetSourceKeys(message);
        message.AdditionalProperties ??= [];
        message.AdditionalProperties[SourceKeysProperty] =
            JsonSerializer.SerializeToElement(known.Union(sections.Select(s => s.SourceKey)));
        return sections;
    }

    /// <summary>Returns one message with a result for every call.</summary>
    /// <param name="seen">
    /// The messages that the model had when it made these calls. Results of other calls in the same response do not
    /// count, because the model has not read them yet.
    /// </param>
    public async Task<ChatMessage> RunAsync(
        AgentRun run, List<ChatMessage> seen, List<FunctionCallContent> calls, CancellationToken cancellationToken)
    {
        var message = new ChatMessage(ChatRole.Tool, new List<AIContent>());
        var asksForReset = calls.Any(c => c.Name == ToolCatalog.ResetDevice);
        foreach (var call in calls)
        {
            object result;
            try
            {
                if (ToolCatalog.For(run.Ticket.DeviceId is not null, run.Ticket.DeviceModelId is not null)
                    .All(t => t.Name != call.Name))
                {
                    throw new ToolException($"The tool '{call.Name}' is not available for this ticket.");
                }

                if (asksForReset && ToolCatalog.IsFinal(call.Name))
                {
                    throw new ToolException("Refused, because the same response also calls ResetDevice.");
                }

                if (run.Status != AgentRunStatus.Running)
                {
                    throw new ToolException("Refused, because an earlier call in the same response was accepted.");
                }

                result = await RunOneAsync(run, seen, call, message, cancellationToken);
            }
            catch (ToolException exception)
            {
                result = new { Error = exception.Message };
            }

            message.Contents.Add(new FunctionResultContent(
                call.CallId, JsonSerializer.SerializeToElement(result, JsonOptions)));
        }

        return message;
    }

    /// <summary>Also used when the run itself gives up. Then there is no category or urgency.</summary>
    public static void EscalateRun(AgentRun run, string reason)
    {
        run.EscalationReason = reason;
        Finish(run, AgentRunStatus.Escalated, AgentOutcome.Escalate, TicketStatus.Escalated);
    }

    private async Task<object> RunOneAsync(
        AgentRun run, List<ChatMessage> seen, FunctionCallContent call, ChatMessage message,
        CancellationToken cancellationToken)
    {
        switch (call.Name)
        {
            case ToolCatalog.SearchManuals:
                var sections = await SearchAsync(run.Ticket, GetText(call, "query"), message, cancellationToken);
                return new { Sections = sections.Select(s => new { s.SourceKey, s.Heading, s.Content }) };

            case ToolCatalog.GetDeviceStatus:
                return DescribeDevice(await LoadDeviceAsync(run, cancellationToken));

            case ToolCatalog.ResetDevice:
                return await ProposeResetAsync(run, seen, call, cancellationToken);

            case ToolCatalog.SubmitDraft:
                var body = GetText(call, "body");
                var citations = await GetCitationsAsync(run, seen, call, cancellationToken);
                SetTriage(run.Ticket, call);
                AddDraft(run, body, citations);
                Finish(run, AgentRunStatus.Completed, AgentOutcome.Draft, TicketStatus.DraftReady);
                return new { Status = "saved" };

            case ToolCatalog.AskCustomer:
                var question = GetText(call, "question");
                SetTriage(run.Ticket, call);
                AddDraft(run, question, []);
                Finish(run, AgentRunStatus.Completed, AgentOutcome.Clarify, TicketStatus.DraftReady);
                return new { Status = "saved" };

            case ToolCatalog.Escalate:
                var reason = GetText(call, "reason");
                SetTriage(run.Ticket, call);
                EscalateRun(run, reason);
                return new { Status = "escalated" };

            default:
                throw new InvalidOperationException($"Tool '{call.Name}' is declared but has no code.");
        }
    }

    private object DescribeDevice(Device device) => new
    {
        device.FirmwareVersion,
        device.BatteryPercent,
        device.LastErrorCode,
        device.LastSeenAt,
        MinutesSinceLastSeen = device.LastSeenAt is { } lastSeen
            ? (int)((settings.DevicesAsOf ?? DateTimeOffset.UtcNow) - lastSeen).TotalMinutes
            : (int?)null,
        Status = JsonSerializer.Deserialize<JsonElement>(device.SimulatedStatus)
    };

    private async Task<object> ProposeResetAsync(
        AgentRun run, List<ChatMessage> seen, FunctionCallContent call, CancellationToken cancellationToken)
    {
        var reason = GetText(call, "reason");
        if (!seen.SelectMany(m => m.Contents).OfType<FunctionCallContent>()
            .Any(c => c.Name == ToolCatalog.GetDeviceStatus))
        {
            throw new ToolException("Refused. Call GetDeviceStatus and read its result first.");
        }

        // The customer's consent cannot be checked here. The human who approves the reset decides on it.
        var device = await LoadDeviceAsync(run, cancellationToken);
        var state = JsonSerializer.Deserialize<DeviceState>(device.SimulatedStatus, JsonOptions)!;
        if (device.LastErrorCode != "E-512"
            || state is not { Mode: "active", Network: "connected", PowerSource: "main", FailedSyncs: >= 2 })
        {
            throw new ToolException(
                "Refused. A reset needs all of: last error E-512, at least 2 failed syncs, mode active, "
                + "network connected, main power.");
        }

        SetTriage(run.Ticket, call);
        var proposal = new ProposedAction
        {
            AgentRunId = run.Id,
            DeviceId = device.Id,
            ToolCallId = call.CallId,
            ToolName = call.Name,
            Reason = reason,
            ExpiresAt = DateTimeOffset.UtcNow + ProposalLifetime
        };
        db.ProposedActions.Add(proposal);
        run.Status = AgentRunStatus.AwaitingApproval;
        run.Outcome = AgentOutcome.ProposeAction;
        run.Ticket.Status = TicketStatus.AwaitingApproval;
        return new { Status = "waiting_for_approval" };
    }

    private async Task<List<MessageCitation>> GetCitationsAsync(
        AgentRun run, List<ChatMessage> seen, FunctionCallContent call, CancellationToken cancellationToken)
    {
        var keys = GetTexts(call, "source_keys").Distinct().ToList();
        var unknown = keys.Except(seen.SelectMany(GetSourceKeys)).ToList();
        if (unknown.Count > 0)
        {
            throw new ToolException(
                $"Not in any search result you have read: {string.Join(", ", unknown)}. Use source_key values from the results.");
        }

        var chunks = await db.ManualChunks
            .Where(c => keys.Contains(c.SourceKey))
            .Select(c => new { c.Id, c.SourceKey, c.Content })
            .ToDictionaryAsync(c => c.SourceKey, cancellationToken);
        if (keys.FirstOrDefault(k => !chunks.ContainsKey(k)) is { } removed)
        {
            throw new ToolException($"The section '{removed}' no longer exists. Search again.");
        }

        return keys.Select(k => new MessageCitation
        {
            ChunkId = chunks[k].Id, SourceKey = k, QuotedText = chunks[k].Content
        }).ToList();
    }

    // Read again each time, because the device can change while the agent works.
    private Task<Device> LoadDeviceAsync(AgentRun run, CancellationToken cancellationToken) =>
        db.Devices.AsNoTracking().SingleAsync(d => d.Id == run.Ticket.DeviceId, cancellationToken);

    private void AddDraft(AgentRun run, string body, List<MessageCitation> citations)
    {
        var message = new TicketMessage
        {
            TicketId = run.TicketId,
            AgentRunId = run.Id,
            Author = MessageAuthor.Ai,
            Status = MessageStatus.Draft,
            Body = body
        };
        message.Citations.AddRange(citations);
        db.TicketMessages.Add(message);
    }

    private static void Finish(AgentRun run, AgentRunStatus status, AgentOutcome outcome, TicketStatus ticketStatus)
    {
        run.Status = status;
        run.Outcome = outcome;
        run.FinishedAt = DateTimeOffset.UtcNow;
        run.Ticket.Status = ticketStatus;
    }

    /// <summary>Checks both values before it changes the ticket, so a refused call changes nothing.</summary>
    private static void SetTriage(Ticket ticket, FunctionCallContent call)
    {
        var category = GetOneOf(call, "category", ToolCatalog.Categories);
        var urgency = GetOneOf(call, "urgency", ToolCatalog.Urgencies);
        (ticket.Category, ticket.Urgency) = (category, urgency);
    }

    private static string GetOneOf(FunctionCallContent call, string name, string[] allowed)
    {
        var value = GetText(call, name);
        return allowed.Contains(value)
            ? value
            : throw new ToolException($"'{name}' must be one of: {string.Join(", ", allowed)}.");
    }

    private static string GetText(FunctionCallContent call, string name) =>
        AsText(GetArgument(call, name)) ?? throw new ToolException($"'{name}' must be a text that is not empty.");

    private static List<string> GetTexts(FunctionCallContent call, string name)
    {
        var texts = GetArgument(call, name) is { ValueKind: JsonValueKind.Array } array
            ? array.EnumerateArray().Select(e => AsText(e)).ToList()
            : [];
        return texts.Count > 0 && texts.All(t => t is not null)
            ? texts.OfType<string>().ToList()
            : throw new ToolException($"'{name}' must be a list with at least one text.");
    }

    // PostgreSQL text cannot store the NUL character (U+0000).
    private static string? AsText(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.String } element && element.GetString() is { } text
        && !string.IsNullOrWhiteSpace(text) && !text.Contains('\0')
            ? text
            : null;

    private static JsonElement? GetArgument(FunctionCallContent call, string name) =>
        call.Arguments?.TryGetValue(name, out var value) is true ? JsonSerializer.SerializeToElement(value) : null;

    /// <summary>The sections that a message showed to the model.</summary>
    public static string[] GetSourceKeys(ChatMessage message) =>
        message.AdditionalProperties?.TryGetValue(SourceKeysProperty, out var value) is true && value is JsonElement keys
            ? keys.Deserialize<string[]>()!
            : [];
}
