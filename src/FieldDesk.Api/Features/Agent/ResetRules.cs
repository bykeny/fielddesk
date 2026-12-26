using System.Text.Json;
using FieldDesk.Api.Data;

namespace FieldDesk.Api.Features.Agent;

/// <param name="Requirement">In plain words, because the model and the person who approves both read it.</param>
/// <param name="Actual">The device's current value. Null if the device did not report it.</param>
public record ResetRuleResult(string Requirement, bool IsMet, string? Actual);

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

    private sealed record Rule(
        string Requirement, Func<Device, DeviceState, bool> IsMetBy, Func<Device, DeviceState, string?> GetActual);

    private static readonly Rule[] Rules =
    [
        new("last error E-512", (device, _) => device.LastErrorCode == "E-512", (device, _) => device.LastErrorCode ?? "none"),
        new("at least 2 failed syncs", (_, state) => state.FailedSyncs >= 2, (_, state) => state.FailedSyncs?.ToString()),
        new("mode active", (_, state) => state.Mode == "active", (_, state) => state.Mode),
        new("network connected", (_, state) => state.Network == "connected", (_, state) => state.Network),
        new("main power", (_, state) => state.PowerSource == "main", (_, state) => state.PowerSource)
    ];

    /// <summary>Tells the model what is needed when its proposal is refused.</summary>
    public static readonly string Description =
        $"A reset needs all of: {string.Join(", ", Rules.Select(r => r.Requirement))}.";

    public static List<ResetRuleResult> Check(Device device)
    {
        var state = GetState(device);
        return Rules
            .Select(r => new ResetRuleResult(r.Requirement, r.IsMetBy(device, state), r.GetActual(device, state)))
            .ToList();
    }

    public static bool AreMetBy(Device device) => Check(device).All(r => r.IsMet);

    /// <summary>What a reset would delete. Null if the device did not report it.</summary>
    public static int? GetUnsentRecords(Device device) => GetState(device).UnsentRecords;

    private static DeviceState GetState(Device device) =>
        JsonSerializer.Deserialize<DeviceState>(device.SimulatedStatus, JsonOptions)!;
}
