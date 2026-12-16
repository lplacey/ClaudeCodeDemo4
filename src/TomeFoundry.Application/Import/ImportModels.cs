using TomeFoundry.Application.Formats;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Research;

namespace TomeFoundry.Application.Import;

/// <summary>What an importer read from a file, before anything is saved.</summary>
public sealed class ImportedManuscript
{
    public string? Title { get; set; }

    public string? Author { get; set; }

    public List<ImportedNode> FrontMatter { get; } = [];

    public List<ImportedNode> Body { get; } = [];

    public List<ImportedNode> BackMatter { get; } = [];

    public List<ImportedResearch> Research { get; } = [];

    /// <summary>Things that couldn't be brought across, shown to the writer after the import.</summary>
    public List<string> Warnings { get; } = [];

    public IEnumerable<ImportedNode> AllNodes() =>
        FrontMatter.Concat(Body).Concat(BackMatter).SelectMany(n => n.SelfAndDescendants());
}

/// <summary>One manuscript item to create. Its type is adjusted to the structure rules before saving.</summary>
public sealed class ImportedNode
{
    public ManuscriptNodeType Type { get; set; }

    public string Title { get; set; } = "";

    public string? Summary { get; set; }

    public List<PmNode> Blocks { get; set; } = [];

    public List<ImportedNode> Children { get; } = [];

    /// <summary>Document notes (Scrivener's notes pane), imported as a research note linked to the item.</summary>
    public List<PmNode>? Notes { get; set; }

    public IEnumerable<ImportedNode> SelfAndDescendants() => Children.SelectMany(c => c.SelfAndDescendants()).Prepend(this);
}

/// <summary>A research item to create (from a Scrivener research folder).</summary>
public sealed class ImportedResearch
{
    public ResearchKind Kind { get; set; }

    public string Title { get; set; } = "";

    public List<PmNode> Notes { get; set; } = [];

    public string? Url { get; set; }

    public string? FileName { get; set; }

    public byte[]? Data { get; set; }
}

public sealed class ImportOptions
{
    /// <summary>Start a new chapter or scene at each heading (Word, Markdown) or chapter line (plain text).</summary>
    public bool SplitAtHeadings { get; set; } = true;

    /// <summary>Start a new scene at scene-break lines such as "* * *", "#" or a horizontal rule.</summary>
    public bool SplitAtSceneBreaks { get; set; } = true;
}

public sealed record ImportResult(
    Guid ProjectId,
    Guid? FirstDocumentId,
    int Documents,
    int Words,
    int ResearchItems,
    IReadOnlyList<string> Warnings);

/// <summary>Reads one family of files (Word, Markdown, plain text, Scrivener) into an <see cref="ImportedManuscript"/>.</summary>
public interface IManuscriptImporter
{
    /// <summary>Shown in the import dialog, e.g. "Word document".</summary>
    string Name { get; }

    /// <summary>Lower-case file extensions including the dot.</summary>
    IReadOnlyList<string> Extensions { get; }

    /// <summary>The stream is seekable (uploads are buffered to a temporary file first).</summary>
    Task<ImportedManuscript> ReadAsync(Stream content, string fileName, ImportOptions options, CancellationToken cancellationToken = default);
}
