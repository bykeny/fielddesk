using System.Text.Json;
using FieldDesk.Api.Data;

namespace FieldDesk.Api.Features.Agent;

/// <summary>
/// The rules from E-512 in the manual that code can check. They are used when the agent proposes a reset, and again when
/// a human approves it. The customer's consent cannot be checked here. The human who approves the reset decides on it.
/// </summary>
public static class ResetRules
{
    public const string Description =
        "A reset needs all of: last error E-512, at least 2 failed syncs, mode active, network connected, main power.";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    /// <summary>The part of devices.simulated_status that the rules need.</summary>
    private sealed record DeviceState(string? Mode, string? Network, string? PowerSource, int? FailedSyncs, int? UnsentRecords);

    public static bool AreMetBy(Device device) =>
        device.LastErrorCode == "E-512"
        && GetState(device) is { Mode: "active", Network: "connected", PowerSource: "main", FailedSyncs: >= 2 };

    /// <summary>What a reset would delete. Null if the device did not report it.</summary>
    public static int? GetUnsentRecords(Device device) => GetState(device).UnsentRecords;

    private static DeviceState GetState(Device device) =>
        JsonSerializer.Deserialize<DeviceState>(device.SimulatedStatus, JsonOptions)!;
}
