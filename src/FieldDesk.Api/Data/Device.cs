namespace FieldDesk.Api.Data;

public class Device
{
    public Guid Id { get; set; }
    public required string Serial { get; set; }

    /// <summary>The customer's name for the vehicle, such as "Van 14".</summary>
    public required string Label { get; set; }

    public int DeviceModelId { get; set; }
    public DeviceModel DeviceModel { get; set; } = null!;
    public required string FirmwareVersion { get; set; }
    public int? BatteryPercent { get; set; }
    public string? LastErrorCode { get; set; }
    public DateTimeOffset? LastSeenAt { get; set; }

    /// <summary>Raw JSON. For an offline device these are the last known values, not live ones.</summary>
    public string SimulatedStatus { get; set; } = "{}";
}
