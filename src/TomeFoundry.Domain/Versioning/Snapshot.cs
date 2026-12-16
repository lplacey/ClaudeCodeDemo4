namespace TomeFoundry.Domain.Versioning;

/// <summary>
/// A saved version of a document (catalog 10.8–10.10, 16.2–16.4). <see cref="Content"/> is the GZip-compressed JSON
/// of the editor document and its plain text, the same format SQL Server's COMPRESS() produces, so DECOMPRESS() can read it.
/// </summary>
public class Snapshot : EntityBase
{
    public Guid ProjectId { get; set; }

    public ContentTarget TargetType { get; set; }

    public Guid TargetId { get; set; }

    public string Label { get; set; } = "";

    /// <summary>Taken by the app (before a restore, or when an editing session starts) rather than by the writer.</summary>
    public bool IsAutomatic { get; set; }

    public int WordCount { get; set; }

    public byte[] Content { get; set; } = [];
}
