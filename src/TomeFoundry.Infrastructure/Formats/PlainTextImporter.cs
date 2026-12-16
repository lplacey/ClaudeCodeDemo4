using System.Text.RegularExpressions;
using TomeFoundry.Application.Formats;
using TomeFoundry.Application.Import;
using TomeFoundry.Domain.Manuscript;

namespace TomeFoundry.Infrastructure.Formats;

/// <summary>
/// Plain-text import (catalog 16.11). Paragraphs are separated by blank lines (hard-wrapped lines are joined), or are
/// single lines when the file has no blank lines. Short lines such as "Chapter 3", "Prologue" or "Part Two" start new
/// chapters and parts.
/// </summary>
public sealed partial class PlainTextImporter : IManuscriptImporter
{
    public string Name => "Text file";

    public IReadOnlyList<string> Extensions { get; } = [".txt", ".text"];

    public async Task<ImportedManuscript> ReadAsync(Stream content, string fileName, ImportOptions options, CancellationToken cancellationToken = default)
    {
        var text = (await TextFiles.ReadTextAsync(content, cancellationToken)).ReplaceLineEndings("\n");
        var paragraphs = BlankLine().IsMatch(text)
            ? BlankLine().Split(text).Select(p => string.Join(' ', p.Split('\n').Select(l => l.Trim())).Trim())
            : text.Split('\n').Select(l => l.Trim());

        var blocks = new List<PmNode>();
        var hasParts = false;
        foreach (var paragraph in paragraphs.Where(p => p.Length > 0))
        {
            if (paragraph.Length <= 80 && PartLine().IsMatch(paragraph))
            {
                blocks.Add(Pm.Heading(1, paragraph));
                hasParts = true;
            }
            else if (paragraph.Length <= 80 && ChapterLine().IsMatch(paragraph))
            {
                blocks.Add(Pm.Heading(2, paragraph));
            }
            else
            {
                blocks.Add(Pm.Paragraph(paragraph));
            }
        }

        var roles = new Dictionary<int, ManuscriptNodeType> { [2] = ManuscriptNodeType.Chapter };
        if (hasParts)
        {
            roles[1] = ManuscriptNodeType.Part;
        }

        var imported = new ImportedManuscript();
        ImportStructure.Build(imported, blocks, options, Path.GetFileNameWithoutExtension(fileName), roles);
        return imported;
    }

    [GeneratedRegex(@"\n[ \t]*\n\s*")]
    private static partial Regex BlankLine();

    [GeneratedRegex(@"^(part|book)\s+(\d+|[ivxlc]+|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PartLine();

    [GeneratedRegex(@"^(chapter\s+(\d+|[ivxlc]+|[a-z-]+)\b|prologue\b|epilogue\b|interlude\b)", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterLine();
}
