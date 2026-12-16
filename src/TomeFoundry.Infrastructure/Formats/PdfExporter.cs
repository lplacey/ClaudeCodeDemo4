using System.Collections.Concurrent;
using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using PdfSharp.Fonts;
using TomeFoundry.Application.Export;
using TomeFoundry.Application.Formats;

namespace TomeFoundry.Infrastructure.Formats;

/// <summary>
/// PDF export (catalog 13.3) with PDFsharp/MigraDoc (MIT). US Letter, 1" margins, Literata 12 pt at 1.5 line spacing,
/// page numbers, chapters on new pages. The font is embedded from the app itself, so the desktop and Docker editions
/// produce identical files. MigraDoc has no strikethrough or highlight, so those marks are dropped.
/// </summary>
public sealed class PdfExporter : IManuscriptExporter
{
    static PdfExporter() => EmbeddedFontResolver.Install();

    public ExportFormat Format => ExportFormat.Pdf;

    public string Extension => ".pdf";

    public string ContentType => "application/pdf";

    public byte[] Write(CompiledManuscript manuscript)
    {
        var document = new Document();
        document.Info.Title = manuscript.Title;
        document.Info.Author = manuscript.Author ?? "";
        DefineStyles(document);

        var section = document.AddSection();
        var setup = section.PageSetup;
        setup.PageFormat = PageFormat.Letter;
        setup.PageWidth = Unit.FromInch(8.5);
        setup.PageHeight = Unit.FromInch(11);
        setup.TopMargin = setup.BottomMargin = setup.LeftMargin = setup.RightMargin = Unit.FromInch(1);
        setup.FooterDistance = Unit.FromInch(0.5);
        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Alignment = ParagraphAlignment.Center;
        footer.Format.Font.Size = 10;
        footer.AddPageField();
        if (manuscript.Items.FirstOrDefault()?.Kind == CompiledKind.TitlePage)
        {
            setup.DifferentFirstPageHeaderFooter = true;
        }

        var pendingBreak = false;
        foreach (var item in manuscript.Items)
        {
            var pageBreak = pendingBreak || item.PageBreakBefore;
            pendingBreak = false;
            switch (item.Kind)
            {
                case CompiledKind.TitlePage:
                    var title = section.AddParagraph(manuscript.Title, "BookTitle");
                    title.Format.SpaceBefore = Unit.FromInch(2.5);
                    if (!string.IsNullOrWhiteSpace(manuscript.Author))
                    {
                        section.AddParagraph($"by {manuscript.Author}", "BookAuthor");
                    }

                    pendingBreak = true;
                    break;
                case CompiledKind.Heading:
                    var heading = section.AddParagraph(item.Title ?? "", $"Heading{item.Level}");
                    heading.Format.PageBreakBefore = pageBreak;
                    break;
                case CompiledKind.SceneBreak:
                    section.AddParagraph(ExportText.SceneBreak, "SceneBreak");
                    break;
                case CompiledKind.Text:
                    var writer = new BlockWriter(section) { PageBreakNext = pageBreak };
                    foreach (var block in item.Blocks ?? [])
                    {
                        writer.Block(block, quote: false);
                    }

                    break;
            }
        }

        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        using var output = new MemoryStream();
        renderer.PdfDocument.Save(output, closeStream: false);
        return output.ToArray();
    }

    private static void DefineStyles(Document document)
    {
        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = EmbeddedFontResolver.FamilyName;
        normal.Font.Size = 12;
        normal.ParagraphFormat.LineSpacingRule = LineSpacingRule.OnePtFive;
        normal.ParagraphFormat.FirstLineIndent = Unit.FromInch(0.4);
        normal.ParagraphFormat.SpaceAfter = 0;
        normal.ParagraphFormat.WidowControl = true;

        var sizes = new[] { 20, 16, 14, 12, 12, 12, 12, 12, 12 };
        for (var level = 1; level <= 9; level++)
        {
            var style = document.Styles[$"Heading{level}"]!;
            style.Font.Name = EmbeddedFontResolver.FamilyName;
            style.Font.Size = sizes[level - 1];
            style.Font.Bold = true;
            style.Font.Italic = level >= 5;
            style.ParagraphFormat.Alignment = level <= 2 ? ParagraphAlignment.Center : ParagraphAlignment.Left;
            style.ParagraphFormat.FirstLineIndent = 0;
            style.ParagraphFormat.SpaceBefore = level <= 2 ? Unit.FromInch(0.8) : Unit.FromPoint(18);
            style.ParagraphFormat.SpaceAfter = Unit.FromPoint(12);
            style.ParagraphFormat.KeepWithNext = true;
            style.ParagraphFormat.LineSpacingRule = LineSpacingRule.Single;
        }

        var bookTitle = document.Styles.AddStyle("BookTitle", StyleNames.Normal);
        bookTitle.Font.Size = 28;
        bookTitle.Font.Bold = true;
        bookTitle.ParagraphFormat.Alignment = ParagraphAlignment.Center;
        bookTitle.ParagraphFormat.FirstLineIndent = 0;
        bookTitle.ParagraphFormat.SpaceAfter = Unit.FromPoint(18);

        var bookAuthor = document.Styles.AddStyle("BookAuthor", StyleNames.Normal);
        bookAuthor.Font.Size = 16;
        bookAuthor.ParagraphFormat.Alignment = ParagraphAlignment.Center;
        bookAuthor.ParagraphFormat.FirstLineIndent = 0;

        var sceneBreak = document.Styles.AddStyle("SceneBreak", StyleNames.Normal);
        sceneBreak.ParagraphFormat.Alignment = ParagraphAlignment.Center;
        sceneBreak.ParagraphFormat.FirstLineIndent = 0;
        sceneBreak.ParagraphFormat.SpaceBefore = sceneBreak.ParagraphFormat.SpaceAfter = Unit.FromPoint(12);

        var quote = document.Styles.AddStyle("Quote", StyleNames.Normal);
        quote.ParagraphFormat.LeftIndent = quote.ParagraphFormat.RightIndent = Unit.FromInch(0.5);
        quote.ParagraphFormat.FirstLineIndent = 0;
        quote.ParagraphFormat.SpaceAfter = Unit.FromPoint(6);

        var list = document.Styles.AddStyle("ListItem", StyleNames.Normal);
        list.ParagraphFormat.LeftIndent = Unit.FromInch(0.5);
        list.ParagraphFormat.FirstLineIndent = Unit.FromInch(-0.25);
    }

    private sealed class BlockWriter(Section section)
    {
        public bool PageBreakNext { get; set; }

        public void Block(PmNode block, bool quote, ListType? listType = null, bool continueList = false)
        {
            switch (block.Type)
            {
                case "paragraph":
                    var paragraph = section.AddParagraph();
                    paragraph.Style = listType is not null ? "ListItem" : quote ? "Quote" : StyleNames.Normal;
                    if (listType is { } type)
                    {
                        paragraph.Format.ListInfo.ListType = type;
                        paragraph.Format.ListInfo.ContinuePreviousList = continueList;
                        paragraph.Format.ListInfo.NumberPosition = Unit.FromInch(0.25);
                    }

                    Fill(paragraph, block);
                    break;
                case "heading":
                    var heading = section.AddParagraph();
                    heading.Style = $"Heading{Math.Min(block.IntAttr("level", 1) + 3, 9)}";
                    Fill(heading, block);
                    break;
                case "blockquote":
                    foreach (var child in block.Children)
                    {
                        Block(child, quote: true);
                    }

                    break;
                case "bulletList" or "orderedList":
                    var kind = block.Type == "bulletList" ? ListType.BulletList1 : ListType.NumberList1;
                    var index = 0;
                    foreach (var item in block.Children)
                    {
                        var first = true;
                        foreach (var child in item.Children)
                        {
                            Block(child, quote, first ? kind : null, continueList: index > 0);
                            first = false;
                        }

                        index++;
                    }

                    break;
                case "horizontalRule":
                    var rule = section.AddParagraph(ExportText.SceneBreak, "SceneBreak");
                    rule.Format.PageBreakBefore = PageBreakNext;
                    PageBreakNext = false;
                    break;
                default:
                    foreach (var child in block.Children)
                    {
                        Block(child, quote);
                    }

                    break;
            }
        }

        private void Fill(MigraDoc.DocumentObjectModel.Paragraph paragraph, PmNode block)
        {
            if (PageBreakNext)
            {
                paragraph.Format.PageBreakBefore = true;
                PageBreakNext = false;
            }

            paragraph.Format.Alignment = block.Attr("textAlign") switch
            {
                "center" => ParagraphAlignment.Center,
                "right" => ParagraphAlignment.Right,
                "justify" => ParagraphAlignment.Justify,
                _ => ParagraphAlignment.Left,
            };

            foreach (var node in block.Children)
            {
                if (node.Type == "hardBreak")
                {
                    paragraph.AddLineBreak();
                }
                else if (node.Text is { Length: > 0 } text)
                {
                    var formatted = paragraph.AddFormattedText(text);
                    formatted.Bold = node.HasMark(Pm.Bold);
                    formatted.Italic = node.HasMark(Pm.Italic);
                    if (node.HasMark(Pm.Underline))
                    {
                        formatted.Underline = Underline.Single;
                    }
                }
            }
        }
    }
}

/// <summary>Serves the bundled Literata faces to PDFsharp for every font family, on every platform.</summary>
internal sealed class EmbeddedFontResolver : IFontResolver
{
    public const string FamilyName = "Literata";

    private static readonly object Gate = new();
    private static readonly ConcurrentDictionary<string, byte[]> Faces = new();

    public static void Install()
    {
        lock (Gate)
        {
            if (GlobalFontSettings.FontResolver is not EmbeddedFontResolver)
            {
                GlobalFontSettings.FontResolver = new EmbeddedFontResolver();
            }
        }
    }

    public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) =>
        new((bold, italic) switch
        {
            (true, true) => "Literata_700Bold_Italic",
            (true, false) => "Literata_700Bold",
            (false, true) => "Literata_400Regular_Italic",
            _ => "Literata_400Regular",
        });

    public byte[] GetFont(string faceName) => Faces.GetOrAdd(faceName, name =>
    {
        using var stream = typeof(EmbeddedFontResolver).Assembly.GetManifestResourceStream($"TomeFoundry.Fonts.{name}.ttf")
            ?? throw new InvalidOperationException($"The bundled font {name} is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    });
}
