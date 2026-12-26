namespace FieldDesk.Api.Features.Devices;

/// <summary>Sends commands to a device. It is an interface, so that tests can use a fake.</summary>
public interface IDeviceGateway
{
    /// <summary>
    /// Restores factory settings and deletes all unsent records. An exception means the same as
    /// <see cref="ResetOutcome.Unknown"/>.
    /// </summary>
    /// <param name="idempotencyKey">Calling again with the same key does not reset the device again.</param>
    Task<ResetResult> ResetAsync(Guid deviceId, Guid idempotencyKey, CancellationToken cancellationToken);
}

/// <param name="Error">Why the reset failed.</param>
public record ResetResult(ResetOutcome Outcome, string? Error = null);

public enum ResetOutcome
{
    Succeeded,

    /// <summary>The device was certainly not reset.</summary>
    Failed,

    /// <summary>The device may have been reset, for example after a timeout.</summary>
    Unknown
}
