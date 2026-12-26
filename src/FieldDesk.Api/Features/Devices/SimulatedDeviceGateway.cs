using System.Text.Json.Nodes;
using FieldDesk.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace FieldDesk.Api.Features.Devices;

/// <summary>
/// Resets the row in the devices table instead of a real device. It uses its own scope, so it never takes part in the
/// caller's transaction, just like an external system.
/// </summary>
public class SimulatedDeviceGateway(IServiceScopeFactory scopes) : IDeviceGateway
{
    // The gateway's own memory, kept in simulated_status. A real gateway would store it on its side.
    private const string KeysProperty = "reset_keys";

    public async Task<ResetResult> ResetAsync(Guid deviceId, Guid idempotencyKey, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FieldDeskDbContext>();
        var key = idempotencyKey.ToString();

        // One statement, so checking the key, remembering it and resetting the device cannot be separated.
        var changed = await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE devices
            SET last_error_code = NULL,
                simulated_status = simulated_status || jsonb_build_object(
                    'unsent_records', 0,
                    'failed_syncs', 0,
                    {KeysProperty}::text, coalesce(simulated_status -> {KeysProperty}::text, '[]') || to_jsonb({key}::text))
            WHERE id = {deviceId}
              AND NOT coalesce(simulated_status -> {KeysProperty}::text, '[]') @> to_jsonb({key}::text)
            """, cancellationToken);

        // Nothing changed: either this key was already used, or there is no such device.
        return changed > 0 || await db.Devices.AnyAsync(d => d.Id == deviceId, cancellationToken)
            ? new ResetResult(ResetOutcome.Succeeded)
            : new ResetResult(ResetOutcome.Failed, "The device does not exist.");
    }

    /// <summary>The status as the device reports it, without what this gateway stores next to it.</summary>
    public static JsonObject GetReportedStatus(Device device)
    {
        var status = JsonNode.Parse(device.SimulatedStatus)!.AsObject();
        status.Remove(KeysProperty);
        return status;
    }
}
