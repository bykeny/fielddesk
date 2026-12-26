using FieldDesk.Api.Features.Devices;

namespace FieldDesk.Tests;

/// <summary>Records every call. Succeeds without changing any device, unless a test gives it another behaviour.</summary>
public sealed class FakeDeviceGateway : IDeviceGateway
{
    public List<(Guid DeviceId, Guid Key)> Calls { get; } = [];

    public Func<CancellationToken, Task<ResetResult>> OnReset { get; set; } =
        _ => Task.FromResult(new ResetResult(ResetOutcome.Succeeded));

    public Task<ResetResult> ResetAsync(Guid deviceId, Guid idempotencyKey, CancellationToken cancellationToken)
    {
        lock (Calls)
        {
            Calls.Add((deviceId, idempotencyKey));
        }

        return OnReset(cancellationToken);
    }
}
