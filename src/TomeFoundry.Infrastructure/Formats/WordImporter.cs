using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using TomeFoundry.Application.Formats;
using TomeFoundry.Application.Import;

namespace TomeFoundry.Infrastructure.Formats;

/// <summary>
/// Word (.docx) import (catalog 16.9). Headings (by built-in style, a style based on one, or an outline level) give the
/// structure; text keeps bold, italic, underline, strike, highlight, alignment, block quotes and lists.
/// </summary>
public sealed partial class WordImporter : IManuscriptImporter
{
    public string Name => "Word document";

    public IReadOnlyList<string> Extensions { get; } = [".docx"];

    public Task<ImportedManuscript> ReadAsync(Stream content, string fileName, ImportOptions options, CancellationToken cancellationToken = default)
    {
        using var document = WordprocessingDocument.Open(content, isEditable: false);
        var main = document.MainDocumentPart ?? throw new InvalidDataException("The document has no body.");
        var body = main.Document?.Body ?? throw new InvalidDataException("The document has no body.");
        var reader = new Reader(main);
        var imported = new ImportedManuscript
        {
            Title = NullIfBlank(document.PackageProperties.Title),
            Author = NullIfBlank(document.PackageProperties.Creator),
        };

        var blocks = reader.Read(body, imported);
        if (body.Descendants<Drawing>().Any() || body.Descendants<DocumentFormat.OpenXml.Vml.ImageData>().Any())
        {
            imported.Warnings.Add("Pictures in the document weren't imported. Add them to the Research library instead.");
        }

        if (main.FootnotesPart?.Footnotes?.Elements<Footnote>().Count() > 2 || main.EndnotesPart?.Endnotes?.Elements<Endnote>().Count() > 2)
        {
            imported.Warnings.Add("Footnotes and endnotes weren't imported.");
        }

        if (main.WordprocessingCommentsPart?.Comments?.HasChildren == true)
        {
            imported.Warnings.Add("Comments weren't imported.");
        }

        ImportStructure.Build(imported, blocks, options, Path.GetFileNameWithoutExtension(fileName));
        return Task.FromResult(imported);
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private enum ParagraphKind
    {
        Normal,
        Title,
        Heading,
        Quote,
    }

    private sealed record StyleInfo(string Name, string? BasedOn, int? OutlineLevel, NumberingProperties? Numbering);

    private sealed record ListParagraph(int NumberingId, bool Ordered, PmNode Paragraph);

    /// <summary>Walks the document body, resolving styles and numbering.</summary>
    private sealed class Reader
    {
        private readonly Dictionary<string, StyleInfo> styles = [];
        private readonly Dictionary<int, Dictionary<int, bool>> orderedLevels = [];

        public Reader(MainDocumentPart main)
        {
            foreach (var style in main.StyleDefinitionsPart?.Styles?.Elements<Style>() ?? [])
            {
                if (style.StyleId?.Value is { } id)
                {
                    styles[id] = new StyleInfo(
                        style.StyleName?.Val?.Value?.ToLowerInvariant() ?? id.ToLowerInvariant(),
                        style.BasedOn?.Val?.Value,
                        style.StyleParagraphProperties?.OutlineLevel?.Val?.Value,
                        style.StyleParagraphProperties?.NumberingProperties);
                }
            }

            var numbering = main.NumberingDefinitionsPart?.Numbering;
            if (numbering is null)
            {
                return;
            }

            var abstracts = numbering.Elements<AbstractNum>()
                .Where(a => a.AbstractNumberId?.Value is not null)
                .ToDictionary(a => a.AbstractNumberId!.Value, a => a.Elements<Level>()
                    .Where(l => l.LevelIndex?.Value is not null)
                    .ToDictionary(l => l.LevelIndex!.Value, l => l.NumberingFormat?.Val?.Value is { } f && f != NumberFormatValues.Bullet && f != NumberFormatValues.None));
            foreach (var instance in numbering.Elements<NumberingInstance>())
            {
                if (instance.NumberID?.Value is { } numId && instance.AbstractNumId?.Val?.Value is { } abstractId && abstracts.TryGetValue(abstractId, out var levels))
                {
                    orderedLevels[numId] = levels;
                }
            }
        }

        public List<PmNode> Read(Body body, ImportedManuscript imported)
        {
            var output = new List<PmNode>();
            var quotes = new List<PmNode>();
            var list = new List<ListParagraph>();

            void FlushQuote()
            {
                if (quotes.Count > 0)
                {
                    output.Add(Pm.Blockquote(quotes.ToList()));
                    quotes.Clear();
                }
            }

            void FlushList()
            {
                if (list.Count == 0)
                {
                    return;
                }

                var items = list.Select(l => Pm.ListItem([l.Paragraph])).ToList();
                output.Add(list[0].Ordered ? Pm.OrderedList(items) : Pm.BulletList(items));
                list.Clear();
            }

            foreach (var paragraph in Paragraphs(body))
            {
                var (kind, level) = Classify(paragraph);
                var inlines = Inlines(paragraph);
                var align = AlignOf(paragraph);
                if (kind == ParagraphKind.Title)
                {
                    var title = string.Concat(inlines.Select(i => i.InnerText())).Trim();
                    if (imported.Title is null && title.Length > 0)
                    {
                        imported.Title = title;
                        continue;
                    }

                    kind = ParagraphKind.Normal;
                }

                var numbering = kind == ParagraphKind.Normal ? NumberingOf(paragraph) : null;
                if (numbering is { } num && inlines.Count > 0)
                {
                    FlushQuote();
                    if (list.Count > 0 && list[0].NumberingId != num.Id)
                    {
                        FlushList();
                    }

                    list.Add(new ListParagraph(num.Id, num.Ordered, Pm.Paragraph(inlines, align)));
                    continue;
                }

                FlushList();
                if (kind == ParagraphKind.Quote)
                {
                    quotes.Add(Pm.Paragraph(inlines, align));
                    continue;
                }

                FlushQuote();
                output.Add(kind == ParagraphKind.Heading ? Pm.Heading(level, inlines, align) : Pm.Paragraph(inlines, align));
            }

            FlushList();
            FlushQuote();
            return output;
        }

        /// <summary>Body paragraphs in reading order, including those inside tables and content controls.</summary>
        private static IEnumerable<Paragraph> Paragraphs(OpenXmlElement container)
        {
            foreach (var element in container.Elements())
            {
                switch (element)
                {
                    case Paragraph paragraph:
                        yield return paragraph;
                        break;
                    case Table or SdtBlock or SdtContentBlock or TableRow or TableCell or CustomXmlBlock:
                        foreach (var inner in Paragraphs(element))
                        {
                            yield return inner;
                        }

                        break;
                    case OpenXmlUnknownElement or AlternateContent:
                        break;
                    default:
                        if (element.LocalName is "sdtContent" or "tbl" or "tr" or "tc")
                        {
                            foreach (var inner in Paragraphs(element))
                            {
                                yield return inner;
                            }
                        }

                        break;
                }
            }
        }

        private (ParagraphKind Kind, int Level) Classify(Paragraph paragraph)
        {
            var properties = paragraph.ParagraphProperties;
            if (properties?.OutlineLevel?.Val?.Value is { } outline && outline < 9)
            {
                return (ParagraphKind.Heading, outline + 1);
            }

            for (var (id, depth) = (properties?.ParagraphStyleId?.Val?.Value, 0); id is not null && depth < 12; depth++)
            {
                if (!styles.TryGetValue(id, out var style))
                {
                    break;
                }

                if (style.Name == "title")
                {
                    return (ParagraphKind.Title, 0);
                }

                if (HeadingName().Match(style.Name) is { Success: true } match)
                {
                    return (ParagraphKind.Heading, int.Parse(match.Groups[1].Value));
                }

                if (style.OutlineLevel is { } level && level < 9)
                {
                    return (ParagraphKind.Heading, level + 1);
                }

                if (style.Name is "quote" or "intense quote" or "block text" or "block quote" or "blockquote")
                {
                    return (ParagraphKind.Quote, 0);
                }

                id = style.BasedOn;
            }

            return (ParagraphKind.Normal, 0);
        }

        private (int Id, bool Ordered)? NumberingOf(Paragraph paragraph)
        {
            var properties = paragraph.ParagraphProperties?.NumberingProperties;
            var styleId = paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
            for (var depth = 0; properties?.NumberingId?.Val?.Value is null && styleId is not null && depth < 12; depth++)
            {
                if (!styles.TryGetValue(styleId, out var style))
                {
                    break;
                }

                properties = style.Numbering ?? properties;
                styleId = style.BasedOn;
            }

            if (properties?.NumberingId?.Val?.Value is not { } numId || numId == 0)
            {
                return null;
            }

            var level = properties.NumberingLevelReference?.Val?.Value ?? 0;
            var ordered = orderedLevels.TryGetValue(numId, out var levels) && levels.GetValueOrDefault(level);
            return (numId, ordered);
        }

        private static string? AlignOf(Paragraph paragraph)
        {
            var value = paragraph.ParagraphProperties?.Justification?.Val?.Value;
            if (value is null)
            {
                return null;
            }

            if (value == JustificationValues.Center)
            {
                return "center";
            }

            if (value == JustificationValues.Right || value == JustificationValues.End)
            {
                return "right";
            }

            return value == JustificationValues.Both || value == JustificationValues.Distribute ? "justify" : null;
        }

        private static List<PmNode> Inlines(Paragraph paragraph)
        {
            var builder = new PmInlineBuilder();
            foreach (var run in paragraph.Descendants<Run>())
            {
                // Tracked deletions and the instruction half of fields aren't part of the visible text.
                if (run.Ancestors<DeletedRun>().Any() || run.Ancestors<MoveFromRun>().Any())
                {
                    continue;
                }

                var marks = MarksOf(run.RunProperties).ToList();
                foreach (var child in run.Elements())
                {
                    switch (child)
                    {
                        case Text text:
                            builder.Add(text.Text, marks);
                            break;
                        case TabChar or PositionalTab:
                            builder.Add(" ", marks);
                            break;
                        case Break br when br.Type?.Value is null || br.Type.Value == BreakValues.TextWrapping:
                            builder.AddBreak();
                            break;
                        case CarriageReturn:
                            builder.AddBreak();
                            break;
                        case NoBreakHyphen:
                            builder.Add("‑", marks);
                            break;
                        case SoftHyphen:
                            break;
                    }
                }
            }

            return builder.Take();
        }

        private static IEnumerable<string> MarksOf(RunProperties? properties)
        {
            if (properties is null)
            {
                yield break;
            }

            if (IsOn(properties.Bold))
            {
                yield return Pm.Bold;
            }

            if (IsOn(properties.Italic))
            {
                yield return Pm.Italic;
            }

            if (properties.Underline is { } underline && (underline.Val?.Value is null || underline.Val.Value != UnderlineValues.None))
            {
                yield return Pm.Underline;
            }

            if (IsOn(properties.Strike) || IsOn(properties.DoubleStrike))
            {
                yield return Pm.Strike;
            }

            if (properties.Highlight is { } highlight && highlight.Val?.Value is { } color && color != HighlightColorValues.None)
            {
                yield return Pm.Highlight;
            }
        }

        private static bool IsOn(OnOffType? value) => value is not null && (value.Val is null || value.Val.Value);
    }

    [GeneratedRegex(@"^heading\s*([1-9])$")]
    private static partial Regex HeadingName();
}
