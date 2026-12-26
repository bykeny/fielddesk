namespace FieldDesk.Api.Data;

/// <summary>A manual section that a draft is based on. The key and text are copies, so they survive re-seeding.</summary>
public class MessageCitation
{
    public int Id { get; set; }
    public Guid MessageId { get; set; }

    /// <summary>Null after the manual was re-seeded, because that replaces its chunks.</summary>
    public int? ChunkId { get; set; }
    public ManualChunk? Chunk { get; set; }

    public required string SourceKey { get; set; }
    public required string QuotedText { get; set; }
}
