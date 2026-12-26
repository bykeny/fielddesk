using System.Text.Json;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Devices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using static FieldDesk.Tests.ScriptedChatClient;

namespace FieldDesk.Tests;

/// <summary>The simulated gateway, with the real database.</summary>
public sealed class DeviceGatewayTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly string _database = postgres.NewDatabase();
    private ApiFactory _api = null!;
    private IDeviceGateway _gateway = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await PostgresFixture.SeedAsync(_database);
        _api = new ApiFactory(_database);
        _gateway = _api.Services.GetRequiredService<IDeviceGateway>();
    }

    public ValueTask DisposeAsync() => _api.DisposeAsync();

    [Fact]
    public async Task A_reset_clears_the_error_and_the_queue_and_changes_nothing_else()
    {
        var before = await GetDevicesAsync();
        var device = before.Single(d => d.Serial == AgentTestHost.ResettableSerial);

        var result = await _gateway.ResetAsync(device.Id, Guid.NewGuid(), Cancel);

        Assert.Equal(new ResetResult(ResetOutcome.Succeeded), result);
        var after = await GetDevicesAsync();
        var reset = after.Single(d => d.Id == device.Id);
        Assert.Null(reset.LastErrorCode);
        var expected = SimulatedDeviceGateway.GetReportedStatus(device);
        expected["unsent_records"] = 0;
        expected["failed_syncs"] = 0;
        Assert.Equal(expected.ToJsonString(), SimulatedDeviceGateway.GetReportedStatus(reset).ToJsonString());

        // With the two changed columns put back, every row must be as it was.
        (reset.LastErrorCode, reset.SimulatedStatus) = (device.LastErrorCode, device.SimulatedStatus);
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(after));
    }

    [Fact]
    public async Task The_same_key_changes_the_device_only_once()
    {
        var device = (await GetDevicesAsync()).Single(d => d.Serial == AgentTestHost.ResettableSerial);
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());

        await _gateway.ResetAsync(device.Id, first, Cancel);
        // New records after the reset. A second reset would delete them.
        await StallAgainAsync(device.Id);
        var repeated = await _gateway.ResetAsync(device.Id, first, Cancel);

        Assert.Equal(ResetOutcome.Succeeded, repeated.Outcome);
        Assert.Equal(("E-512", 7), await GetErrorAndUnsentAsync(device.Id));

        // Another key is another reset. After it, the first key must still be remembered.
        await _gateway.ResetAsync(device.Id, second, Cancel);
        Assert.Equal((null, 0), await GetErrorAndUnsentAsync(device.Id));
        await StallAgainAsync(device.Id);
        await _gateway.ResetAsync(device.Id, first, Cancel);
        Assert.Equal(("E-512", 7), await GetErrorAndUnsentAsync(device.Id));
    }

    [Fact]
    public async Task An_unknown_device_is_a_definite_failure() =>
        Assert.Equal(ResetOutcome.Failed, (await _gateway.ResetAsync(Guid.NewGuid(), Guid.NewGuid(), Cancel)).Outcome);

    [Fact]
    public async Task The_model_never_sees_the_keys_of_the_gateway()
    {
        var chat = new ScriptedChatClient(
            Reply(Call("GetDeviceStatus")),
            Reply(Call("Escalate", new { reason = "Not covered.", category = "other", urgency = "low" })));
        await using var host = await AgentTestHost.StartAsync(postgres, chat, AgentTestHost.ResettableSerial);
        await using var db = PostgresFixture.CreateContext(host.Database);
        var deviceId = await db.Devices.Where(d => d.Serial == AgentTestHost.ResettableSerial)
            .Select(d => d.Id).SingleAsync(Cancel);
        await using var api = new ApiFactory(host.Database);
        await api.Services.GetRequiredService<IDeviceGateway>().ResetAsync(deviceId, Guid.NewGuid(), Cancel);

        await host.RunAsync();

        var status = chat.LastResults().Values.Single().GetProperty("status");
        Assert.Equal(
            ["failed_syncs", "ignition", "mode", "network", "power_source", "supply_voltage", "unsent_records"],
            status.EnumerateObject().Select(p => p.Name).Order());
    }

    private async Task StallAgainAsync(Guid deviceId)
    {
        await using var db = PostgresFixture.CreateContext(_database);
        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE devices
            SET last_error_code = 'E-512', simulated_status = simulated_status || jsonb_build_object('unsent_records', 7)
            WHERE id = {deviceId}
            """, Cancel);
    }

    private async Task<(string? Error, int Unsent)> GetErrorAndUnsentAsync(Guid deviceId)
    {
        var device = (await GetDevicesAsync()).Single(d => d.Id == deviceId);
        return (device.LastErrorCode, (int)SimulatedDeviceGateway.GetReportedStatus(device)["unsent_records"]!);
    }

    private async Task<List<Device>> GetDevicesAsync()
    {
        await using var db = PostgresFixture.CreateContext(_database);
        return await db.Devices.AsNoTracking().OrderBy(d => d.Serial).ToListAsync(Cancel);
    }
}
