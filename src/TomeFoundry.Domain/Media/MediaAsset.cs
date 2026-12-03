namespace TomeFoundry.Domain.Media;

/// <summary>Metadata for a file held in the file store. The bytes never live in SQL Server.</summary>
public class MediaAsset : EntityBase
{
    /// <summary>The project the file belongs to; access to the file follows access to the project.</summary>
    public Guid? ProjectId { get; set; }

    public string OriginalFileName { get; set; } = "";

    public string ContentType { get; set; } = "";

    public long SizeBytes { get; set; }

    /// <summary>Path relative to the configured media root, using forward slashes.</summary>
    public string RelativePath { get; set; } = "";
}
