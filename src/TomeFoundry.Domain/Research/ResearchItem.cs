namespace TomeFoundry.Domain.Research;

/// <summary>
/// One item in a project's research library (catalog 7.1–7.11): a note, an image, a PDF, a web link or another file.
/// Every kind can carry rich-text notes (<see cref="ContentJson"/>); files live in the file store via <see cref="MediaId"/>.
/// </summary>
public class ResearchItem : EntityBase
{
    public Guid ProjectId { get; set; }

    public ResearchKind Kind { get; set; }

    public string Title { get; set; } = "";

    /// <summary>The bookmarked address, for links.</summary>
    public string? Url { get; set; }

    /// <summary>The stored file, for images, PDFs and other files.</summary>
    public Guid? MediaId { get; set; }

    /// <summary>The editor's ProseMirror document for the item's notes (empty when there are none).</summary>
    public string ContentJson { get; set; } = "";

    public string PlainText { get; set; } = "";

    /// <summary>An idea or snippet kept in the Stash (catalog 7.19, 7.20) rather than in the research library.</summary>
    public bool IsStashed { get; set; }
}

public enum ResearchKind
{
    Note,
    Image,
    Pdf,
    Link,
    File,
}
