using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using TomeFoundry.Application.Export;
using TomeFoundry.Application.Formats;

namespace TomeFoundry.Infrastructure.Formats;

/// <summary>
/// Word export (catalog 13.2) in standard manuscript layout: Times New Roman 12 pt, double spaced, first-line indents,
/// US Letter with 1" margins and page numbers. Parts, chapters and scenes use Word's Heading 1–3 styles, so the
/// navigation pane shows the structure and the file imports back with the same chapters and scenes.
/// </summary>
public sealed class DocxExporter : IManuscriptExporter
{
    private const string BulletNumbering = "1";

    public ExportFormat Format => ExportFormat.Docx;

    public string Extension => ".docx";

    public string ContentType => "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    public byte[] Write(CompiledManuscript manuscript)
    {
        using var output = new MemoryStream();
        using (var document = WordprocessingDocument.Create(output, WordprocessingDocumentType.Document))
        {
            document.PackageProperties.Title = manuscript.Title;
            document.PackageProperties.Creator = manuscript.Author;
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body());
            AddStyles(main);
            var numbering = AddNumbering(main);
            var writer = new Writer(main.Document.Body!, numbering);

            var pendingBreak = false;
            foreach (var item in manuscript.Items)
            {
                var pageBreak = pendingBreak || item.PageBreakBefore;
                pendingBreak = false;
                switch (item.Kind)
                {
                    case CompiledKind.TitlePage:
                        writer.Add(Paragraph("Title", manuscript.Title, spacingBefore: 4320));
                        if (!string.IsNullOrWhiteSpace(manuscript.Author))
                        {
                            writer.Add(Paragraph("Subtitle", $"by {manuscript.Author}"));
                        }

                        pendingBreak = true;
                        break;
                    case CompiledKind.Heading:
                        writer.Add(Paragraph($"Heading{item.Level}", item.Title ?? "", pageBreak: pageBreak));
                        break;
                    case CompiledKind.SceneBreak:
                        writer.Add(Paragraph("SceneBreak", ExportText.SceneBreak));
                        break;
                    case CompiledKind.Text:
                        writer.PageBreakNext = pageBreak;
                        foreach (var block in item.Blocks ?? [])
                        {
                            writer.Block(block, quote: false);
                        }

                        break;
                }
            }

            AddSection(main);
            main.Document.Save();
        }

        return output.ToArray();
    }

    private static Paragraph Paragraph(string style, string text, bool pageBreak = false, int? spacingBefore = null)
    {
        var properties = new ParagraphProperties(new ParagraphStyleId { Val = style });
        if (pageBreak)
        {
            properties.Append(new PageBreakBefore());
        }

        if (spacingBefore is { } before)
        {
            properties.Append(new SpacingBetweenLines { Before = before.ToString() });
        }

        return new Paragraph(properties, new Run(new Text(text) { Space = SpaceProcessingModeValues.Preserve }));
    }

    private sealed class Writer(Body body, Numbering numbering)
    {
        private int nextNumberingId = 2;

        public bool PageBreakNext { get; set; }

        public void Add(Paragraph paragraph) => body.Append(paragraph);

        public void Block(PmNode block, bool quote, string? numberingId = null)
        {
            switch (block.Type)
            {
                case "paragraph":
                    Add(TextParagraph(block, numberingId is not null ? "ListParagraph" : quote ? "Quote" : "Normal", numberingId));
                    break;
                case "heading":
                    Add(TextParagraph(block, $"Heading{Math.Min(block.IntAttr("level", 1) + 3, 6)}", null));
                    break;
                case "blockquote":
                    foreach (var child in block.Children)
                    {
                        Block(child, quote: true);
                    }

                    break;
                case "bulletList" or "orderedList":
                    var id = block.Type == "bulletList" ? BulletNumbering : NewOrderedNumbering(block.IntAttr("start", 1));
                    foreach (var item in block.Children)
                    {
                        var first = true;
                        foreach (var child in item.Children)
                        {
                            // Only an item's first paragraph carries the bullet or number.
                            Block(child, quote, first ? id : null);
                            first = false;
                        }
                    }

                    break;
                case "horizontalRule":
                    Add(Paragraph("SceneBreak", ExportText.SceneBreak, PageBreakNext));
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

        private Paragraph TextParagraph(PmNode block, string style, string? numberingId)
        {
            var properties = new ParagraphProperties(new ParagraphStyleId { Val = style });
            if (PageBreakNext)
            {
                properties.Append(new PageBreakBefore());
                PageBreakNext = false;
            }

            if (numberingId is not null)
            {
                properties.Append(new NumberingProperties(new NumberingLevelReference { Val = 0 }, new NumberingId { Val = int.Parse(numberingId) }));
            }

            var align = block.Attr("textAlign") switch
            {
                "center" => JustificationValues.Center,
                "right" => JustificationValues.Right,
                "justify" => JustificationValues.Both,
                _ => (JustificationValues?)null,
            };
            if (align is { } a)
            {
                properties.Append(new Justification { Val = a });
            }

            var paragraph = new Paragraph(properties);
            foreach (var node in block.Children)
            {
                if (node.Type == "hardBreak")
                {
                    paragraph.Append(new Run(new Break()));
                }
                else if (node.Text is { Length: > 0 } text)
                {
                    var run = new Run();
                    var runProperties = new RunProperties();
                    if (node.HasMark(Pm.Bold))
                    {
                        runProperties.Append(new Bold());
                    }

                    if (node.HasMark(Pm.Italic))
                    {
                        runProperties.Append(new Italic());
                    }

                    if (node.HasMark(Pm.Strike))
                    {
                        runProperties.Append(new Strike());
                    }

                    if (node.HasMark(Pm.Highlight))
                    {
                        runProperties.Append(new Highlight { Val = HighlightColorValues.Yellow });
                    }

                    if (node.HasMark(Pm.Underline))
                    {
                        runProperties.Append(new Underline { Val = UnderlineValues.Single });
                    }

                    if (runProperties.HasChildren)
                    {
                        run.Append(runProperties);
                    }

                    run.Append(new Text(text) { Space = SpaceProcessingModeValues.Preserve });
                    paragraph.Append(run);
                }
            }

            return paragraph;
        }

        /// <summary>Each ordered list restarts its numbering, so it gets its own numbering instance.</summary>
        private string NewOrderedNumbering(int start)
        {
            var id = nextNumberingId++;
            numbering.Append(new NumberingInstance(
                new AbstractNumId { Val = 2 },
                new LevelOverride(new StartOverrideNumberingValue { Val = start }) { LevelIndex = 0 })
            { NumberID = id });
            return id.ToString();
        }
    }

    private static void AddStyles(MainDocumentPart main)
    {
        const string font = "Times New Roman";
        static RunFonts Fonts() => new() { Ascii = font, HighAnsi = font, ComplexScript = font, EastAsia = font };
        static Style ParagraphStyle(string id, string name, OpenXmlElement? paragraph = null, OpenXmlElement? run = null, bool basedOnNormal = true)
        {
            var style = new Style(new StyleName { Val = name }) { Type = StyleValues.Paragraph, StyleId = id, CustomStyle = false };
            if (basedOnNormal)
            {
                style.Append(new BasedOn { Val = "Normal" }, new NextParagraphStyle { Val = "Normal" });
            }

            style.Append(new PrimaryStyle());
            if (paragraph is not null)
            {
                style.Append(paragraph);
            }

            if (run is not null)
            {
                style.Append(run);
            }

            return style;
        }

        // Run properties must follow the schema order: bold, italic, size.
        static StyleRunProperties HeadingRun(int level, string size)
        {
            var run = new StyleRunProperties(new Bold());
            if (level >= 5)
            {
                run.Append(new Italic());
            }

            run.Append(new FontSize { Val = size });
            return run;
        }

        static StyleParagraphProperties HeadingParagraph(int outline, bool centred) => new(
            new KeepNext(),
            new SpacingBetweenLines { Before = "480", After = "240", Line = "240", LineRule = LineSpacingRuleValues.Auto },
            new Indentation { FirstLine = "0" },
            new Justification { Val = centred ? JustificationValues.Center : JustificationValues.Left },
            new OutlineLevel { Val = outline });

        var styles = new Styles(
            new DocDefaults(
                new RunPropertiesDefault(new RunPropertiesBaseStyle(Fonts(), new FontSize { Val = "24" }, new Languages { Val = "en-US" })),
                new ParagraphPropertiesDefault(new ParagraphPropertiesBaseStyle(new SpacingBetweenLines { After = "0", Line = "480", LineRule = LineSpacingRuleValues.Auto }))),
            ParagraphStyle("Normal", "Normal", new StyleParagraphProperties(new Indentation { FirstLine = "720" }), basedOnNormal: false),
            ParagraphStyle("Title", "Title",
                new StyleParagraphProperties(new SpacingBetweenLines { After = "240", Line = "240", LineRule = LineSpacingRuleValues.Auto }, new Indentation { FirstLine = "0" }, new Justification { Val = JustificationValues.Center }),
                new StyleRunProperties(new Bold(), new FontSize { Val = "48" })),
            ParagraphStyle("Subtitle", "Subtitle",
                new StyleParagraphProperties(new Indentation { FirstLine = "0" }, new Justification { Val = JustificationValues.Center }),
                new StyleRunProperties(new FontSize { Val = "28" })),
            ParagraphStyle("SceneBreak", "Scene Break",
                new StyleParagraphProperties(new SpacingBetweenLines { Before = "240", After = "240" }, new Indentation { FirstLine = "0" }, new Justification { Val = JustificationValues.Center })),
            ParagraphStyle("Quote", "Quote",
                new StyleParagraphProperties(new Indentation { Left = "720", Right = "720", FirstLine = "0" })),
            ParagraphStyle("ListParagraph", "List Paragraph",
                new StyleParagraphProperties(new Indentation { Left = "720", Hanging = "360" })));

        var sizes = new[] { "40", "32", "28", "24", "24", "24" };
        for (var level = 1; level <= 6; level++)
        {
            styles.Append(ParagraphStyle($"Heading{level}", $"heading {level}",
                HeadingParagraph(level - 1, centred: level <= 2),
                HeadingRun(level, sizes[level - 1])));
        }

        main.AddNewPart<StyleDefinitionsPart>().Styles = styles;
    }

    private static Numbering AddNumbering(MainDocumentPart main)
    {
        static AbstractNum List(int id, NumberFormatValues format, string text) => new(
            new MultiLevelType { Val = MultiLevelValues.SingleLevel },
            new Level(
                new StartNumberingValue { Val = 1 },
                new NumberingFormat { Val = format },
                new LevelText { Val = text },
                new LevelJustification { Val = LevelJustificationValues.Left },
                new PreviousParagraphProperties(new Indentation { Left = "720", Hanging = "360" }))
            { LevelIndex = 0 })
        { AbstractNumberId = id };

        var numbering = new Numbering(
            List(1, NumberFormatValues.Bullet, "•"),
            List(2, NumberFormatValues.Decimal, "%1."),
            new NumberingInstance(new AbstractNumId { Val = 1 }) { NumberID = int.Parse(BulletNumbering) });
        main.AddNewPart<NumberingDefinitionsPart>().Numbering = numbering;
        return numbering;
    }

    private static void AddSection(MainDocumentPart main)
    {
        var footerPart = main.AddNewPart<FooterPart>();
        footerPart.Footer = new Footer(new Paragraph(
            new ParagraphProperties(new Indentation { FirstLine = "0" }, new Justification { Val = JustificationValues.Center }),
            new SimpleField(new Run(new Text("1"))) { Instruction = " PAGE " }));

        main.Document.Body!.Append(new SectionProperties(
            new FooterReference { Type = HeaderFooterValues.Default, Id = main.GetIdOfPart(footerPart) },
            new PageSize { Width = 12240, Height = 15840 },
            new PageMargin { Top = 1440, Right = 1440, Bottom = 1440, Left = 1440, Header = 720, Footer = 720, Gutter = 0 }));
    }
}
