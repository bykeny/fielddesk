namespace FieldDesk.Api.Data;

public class Manual
{
    public int Id { get; set; }
    public int DeviceModelId { get; set; }
    public DeviceModel DeviceModel { get; set; } = null!;
    public ManualKind Kind { get; set; }
    public required string Title { get; set; }
    public required string SourcePath { get; set; }
    public required string ContentHash { get; set; }
}

public enum ManualKind
{
    Manual,
    KnownIssue
}
