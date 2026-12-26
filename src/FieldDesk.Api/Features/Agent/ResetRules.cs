using System.Text.Json;
using FieldDesk.Api.Data;

namespace FieldDesk.Api.Features.Agent;

/// <param name="Sentence">The rule for the person who decides, such as "The tracker is active".</param>
/// <param name="Actual">The device's current value. Null if the device did not report it.</param>
public record ResetRuleResult(string Sentence, bool IsMet, string? Actual);

/// <summary>
/// The rules from E-512 in the manual that code can check. They are used when the agent proposes a reset, when a human
/// looks at the proposal, and again when the human approves it. The customer's consent cannot be checked here. The human
/// who approves the reset decides on it.
/// </summary>
public static class ResetRules
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    /// <summary>The part of devices.simulated_status that the rules need.</summary>
    private sealed record DeviceState(string? Mode, string? Network, string? PowerSource, int? FailedSyncs, int? UnsentRecords);

    /// <param name="Requirement">The short form for the model. Changing it changes what the agent reads.</param>
    private sealed record Rule(
        string Requirement, string Sentence, Func<Device, DeviceState, bool> IsMetBy, Func<Device, DeviceState, string?> GetActual);

    private static readonly Rule[] Rules =
    [
        new("last error E-512", "The last error is E-512",
            (device, _) => device.LastErrorCode == "E-512", (device, _) => device.LastErrorCode ?? "none"),
        new("at least 2 failed syncs", "At least 2 syncs have failed",
            (_, state) => state.FailedSyncs >= 2, (_, state) => state.FailedSyncs?.ToString()),
        new("mode active", "The tracker is active",
            (_, state) => state.Mode == "active", (_, state) => state.Mode),
        new("network connected", "The tracker is connected to the network",
            (_, state) => state.Network == "connected", (_, state) => state.Network),
        new("main power", "The tracker runs on main power",
            (_, state) => state.PowerSource == "main", (_, state) => state.PowerSource)
    ];

    /// <summary>Tells the model what is needed when its proposal is refused.</summary>
    public static readonly string Description =
        $"A reset needs all of: {string.Join(", ", Rules.Select(r => r.Requirement))}.";

    public static List<ResetRuleResult> Check(Device device)
    {
        var state = GetState(device);
        return Rules
            .Select(r => new ResetRuleResult(r.Sentence, r.IsMetBy(device, state), r.GetActual(device, state)))
            .ToList();
    }

    public static bool AreMetBy(Device device) => Check(device).All(r => r.IsMet);

    /// <summary>What a reset would delete. Null if the device did not report it.</summary>
    public static int? GetUnsentRecords(Device device) => GetState(device).UnsentRecords;

    private static DeviceState GetState(Device device) =>
        JsonSerializer.Deserialize<DeviceState>(device.SimulatedStatus, JsonOptions)!;
}
