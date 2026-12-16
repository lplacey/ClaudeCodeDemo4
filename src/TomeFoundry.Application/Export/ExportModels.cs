using TomeFoundry.Application.Formats;

namespace TomeFoundry.Application.Export;

public enum ExportFormat
{
    Docx,
    Pdf,
    Markdown,
    PlainText,
    Rtf,
}

/// <summary>
/// The single default compile profile (catalog 13.1): title page, front matter, chapters on new pages, scenes separated
/// by a centred "* * *" (or titled), back matter. Full compile profiles come in Phase 3.
/// </summary>
public sealed class ExportOptions
{
    public ExportFormat Format { get; set; } = ExportFormat.Docx;

    public bool IncludeFrontMatter { get; set; } = true;

    public bool IncludeBackMatter { get; set; } = true;

    /// <summary>Show each scene's title as a heading instead of a scene break.</summary>
    public bool SceneTitles { get; set; }

    /// <summary>Start each part and chapter on a new page (DOCX, PDF and RTF).</summary>
    public bool ChapterPageBreaks { get; set; } = true;

    /// <summary>Export only this part, chapter or other item and everything beneath it.</summary>
    public Guid? RootNodeId { get; set; }
}

public enum CompiledKind
{
    /// <summary>A generated title page (project title and author).</summary>
    TitlePage,

    /// <summary>Level 1 = part, 2 = chapter or front/back-matter page, 3 = scene.</summary>
    Heading,

    SceneBreak,

    Text,
}

public sealed record CompiledItem(CompiledKind Kind, int Level = 0, string? Title = null, IReadOnlyList<PmNode>? Blocks = null, bool PageBreakBefore = false);

/// <summary>The manuscript flattened into reading order, ready for any exporter.</summary>
public sealed class CompiledManuscript
{
    public string Title { get; init; } = "";

    public string? Author { get; init; }

    public List<CompiledItem> Items { get; } = [];
}

public sealed record ExportFile(byte[] Content, string FileName, string ContentType);

/// <summary>Writes a compiled manuscript in one format (catalog 13.2, 13.3, 13.6–13.8).</summary>
public interface IManuscriptExporter
{
    ExportFormat Format { get; }

    string Extension { get; }

    string ContentType { get; }

    byte[] Write(CompiledManuscript manuscript);
}

/// <summary>The scene-break marker every exporter writes; importers recognise it.</summary>
public static class ExportText
{
    public const string SceneBreak = "* * *";
}
