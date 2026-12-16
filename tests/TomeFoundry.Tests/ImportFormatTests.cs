using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using TomeFoundry.Application;
using TomeFoundry.Application.Formats;
using TomeFoundry.Application.Import;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Research;
using TomeFoundry.Infrastructure.Formats;

namespace TomeFoundry.Tests;

/// <summary>Word, Markdown, plain-text, RTF and Scrivener import, and the shared structure rules. No database needed.</summary>
public sealed class ImportFormatTests
{
    private static readonly ImportOptions Defaults = new();

    /// <summary>The imported tree as "Type:Title" with one dash per level, e.g. "Chapter:One | -Scene:Arrival".</summary>
    internal static string Shape(IEnumerable<ImportedNode> nodes)
    {
        var parts = new List<string>();
        void Visit(ImportedNode node, int depth)
        {
            parts.Add($"{new string('-', depth)}{node.Type}:{node.Title}");
            foreach (var child in node.Children)
            {
                Visit(child, depth + 1);
            }
        }

        foreach (var node in nodes)
        {
            Visit(node, 0);
        }

        return string.Join(" | ", parts);
    }

    private static string Text(ImportedNode node) => Pm.PlainText(node.Blocks);

    private static Task<ImportedManuscript> Read(IManuscriptImporter importer, string text, string fileName, ImportOptions? options = null) =>
        importer.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(text)), fileName, options ?? Defaults);

    // ---------------------------------------------------------------- structure

    [Fact]
    public void OneHeadingLevelGivesChapters()
    {
        var imported = new ImportedManuscript();
        ImportStructure.Build(imported, [Pm.Heading(1, "One"), Pm.Paragraph("a"), Pm.Heading(1, "Two"), Pm.Paragraph("b")], Defaults, "File");
        Assert.Equal("Chapter:One | Chapter:Two", Shape(imported.Body));
        Assert.Equal("b", Text(imported.Body[1]));
    }

    [Fact]
    public void TwoLevelsGiveChaptersAndScenesOrPartsAndChapters()
    {
        var scenes = new ImportedManuscript();
        ImportStructure.Build(scenes, [Pm.Heading(1, "One"), Pm.Heading(2, "Arrival"), Pm.Paragraph("x"), Pm.Heading(2, "Night")], Defaults, "File");
        Assert.Equal("Chapter:One | -Scene:Arrival | -Scene:Night", Shape(scenes.Body));

        var parts = new ImportedManuscript();
        ImportStructure.Build(parts, [Pm.Heading(1, "Part One"), Pm.Heading(2, "Chapter 1"), Pm.Heading(1, "Part Two"), Pm.Heading(2, "Chapter 2")], Defaults, "File");
        Assert.Equal("Part:Part One | -Chapter:Chapter 1 | Part:Part Two | -Chapter:Chapter 2", Shape(parts.Body));
    }

    [Fact]
    public void ThreeLevelsGivePartsChaptersAndScenesAndDeeperHeadingsStayInTheText()
    {
        var imported = new ImportedManuscript();
        ImportStructure.Build(imported,
        [
            Pm.Heading(1, "Book"), Pm.Heading(2, "Ch"), Pm.Heading(3, "Sc"), Pm.Paragraph("text"), Pm.Heading(4, "A letter"), Pm.Paragraph("Dear…"),
        ], Defaults, "File");
        Assert.Equal("Part:Book | -Chapter:Ch | --Scene:Sc", Shape(imported.Body));
        var scene = imported.Body[0].Children[0].Children[0];
        Assert.Equal("heading", scene.Blocks[1].Type);
        Assert.Equal(1, scene.Blocks[1].IntAttr("level", 0));
    }

    [Fact]
    public void ALoneTopHeadingIsTheTitleAndTextBeforeTheFirstChapterIsAFrontMatterPage()
    {
        var imported = new ImportedManuscript();
        ImportStructure.Build(imported,
        [
            Pm.Heading(1, "The Novel"), Pm.Paragraph("For my mother."), Pm.Heading(2, "One"), Pm.Paragraph("a"), Pm.Heading(2, "Two"),
        ], Defaults, "File");
        Assert.Equal("The Novel", imported.Title);
        Assert.Equal("Chapter:One | Chapter:Two", Shape(imported.Body));
        Assert.Equal("Page:Opening Pages", Shape(imported.FrontMatter));
    }

    [Fact]
    public void SceneBreaksSplitChaptersIntoScenes()
    {
        var imported = new ImportedManuscript();
        ImportStructure.Build(imported,
        [
            Pm.Heading(1, "One"), Pm.Paragraph("first"), Pm.Paragraph("* * *"), Pm.Paragraph("second"), Pm.Paragraph("#"), Pm.Paragraph("third"),
            Pm.Heading(1, "Two"), Pm.Paragraph("only"),
        ], Defaults, "File");
        Assert.Equal("Chapter:One | -Scene:Scene 1 | -Scene:Scene 2 | -Scene:Scene 3 | Chapter:Two", Shape(imported.Body));
        Assert.Equal("second", Text(imported.Body[0].Children[1]));

        var unsplit = new ImportedManuscript();
        ImportStructure.Build(unsplit, [Pm.Heading(1, "One"), Pm.Paragraph("a"), Pm.HorizontalRule(), Pm.Paragraph("b")],
            new ImportOptions { SplitAtSceneBreaks = false }, "File");
        Assert.Equal("Chapter:One", Shape(unsplit.Body));
    }

    [Fact]
    public void AFileWithoutHeadingsIsOneChapterNamedAfterTheFile()
    {
        var imported = new ImportedManuscript();
        ImportStructure.Build(imported, [Pm.Paragraph(""), Pm.Paragraph("Once."), Pm.Paragraph("")], Defaults, "Draft 3");
        Assert.Equal("Chapter:Draft 3", Shape(imported.Body));
        Assert.Single(imported.Body[0].Blocks); // blank paragraphs at the ends are trimmed
    }

    [Fact]
    public void NormalizeMakesAnyTreeFitTheStructureRules()
    {
        var nested = new ImportedNode { Type = ManuscriptNodeType.Chapter, Title = "Outer" };
        var inner = new ImportedNode { Type = ManuscriptNodeType.Chapter, Title = "Inner" };
        inner.Children.Add(new ImportedNode { Type = ManuscriptNodeType.Scene, Title = "Deep" });
        nested.Children.Add(inner);
        nested.Children.Add(new ImportedNode { Type = ManuscriptNodeType.Part, Title = "Odd part" });
        var parentScene = new ImportedNode { Type = ManuscriptNodeType.Scene, Title = "Scene with children" };
        parentScene.Children.Add(new ImportedNode { Type = ManuscriptNodeType.Page, Title = "Child" });
        ImportStructure.Normalize([nested, parentScene], ManuscriptNodeType.Body);
        Assert.Equal(
            "Chapter:Outer | -Folder:Inner | --Scene:Deep | -Folder:Odd part | Chapter:Scene with children | -Scene:Child",
            Shape([nested, parentScene]));

        var page = new ImportedNode { Type = ManuscriptNodeType.Chapter, Title = "Preface" };
        ImportStructure.Normalize([page], ManuscriptNodeType.FrontMatter);
        Assert.Equal(ManuscriptNodeType.Page, page.Type);
    }

    // ---------------------------------------------------------------- Markdown

    [Fact]
    public async Task MarkdownKeepsStructureMarksListsAndFrontMatter()
    {
        var imported = await Read(new MarkdownImporter(), """
            ---
            title: "Sea Glass"
            author: Ann Writer
            ---

            # Chapter One

            It was **bold** and *quiet* and ~~gone~~ and ==bright==.
            A soft line.

            > Quoted

            - one
            - two

            3. three
            4. four

            ***

            After the break.

            # Chapter Two

            Done.
            """, "book.md");

        Assert.Equal("Sea Glass", imported.Title);
        Assert.Equal("Ann Writer", imported.Author);
        Assert.Equal("Chapter:Chapter One | -Scene:Scene 1 | -Scene:Scene 2 | Chapter:Chapter Two", Shape(imported.Body));

        var blocks = imported.Body[0].Children[0].Blocks;
        var paragraph = blocks[0];
        Assert.Contains(paragraph.Children, n => n.Text == "bold" && n.HasMark(Pm.Bold));
        Assert.Contains(paragraph.Children, n => n.Text == "quiet" && n.HasMark(Pm.Italic));
        Assert.Contains(paragraph.Children, n => n.Text == "gone" && n.HasMark(Pm.Strike));
        Assert.Contains(paragraph.Children, n => n.Text == "bright" && n.HasMark(Pm.Highlight));
        Assert.Contains("A soft line.", paragraph.InnerText());
        Assert.Equal(["paragraph", "blockquote", "bulletList", "orderedList"], blocks.Select(b => b.Type));
        Assert.Equal(3, blocks[3].IntAttr("start", 1));
        Assert.Equal("After the break.", Text(imported.Body[0].Children[1]));
    }

    // ---------------------------------------------------------------- plain text

    [Fact]
    public async Task PlainTextFindsChapterLinesAndJoinsWrappedLines()
    {
        var imported = await Read(new PlainTextImporter(), "PART ONE\r\n\r\nChapter 1\r\n\r\nThe rain came\r\ndown hard.\r\n\r\nShe ran.\r\n\r\n* * *\r\n\r\nLater.\r\n\r\nPrologue to nothing is a sentence, not a heading because it runs on and on and on past eighty characters.\r\n\r\nChapter 2\r\n\r\nEnd.", "novel.txt");
        Assert.Equal("Part:PART ONE | -Chapter:Chapter 1 | --Scene:Scene 1 | --Scene:Scene 2 | -Chapter:Chapter 2", Shape(imported.Body));
        Assert.Equal("The rain came down hard.\nShe ran.", Text(imported.Body[0].Children[0].Children[0]));
    }

    [Fact]
    public async Task PlainTextWithoutBlankLinesUsesOneParagraphPerLineAndReadsWindows1252()
    {
        var bytes = new byte[] { (byte)'C', (byte)'a', (byte)'f', 0xE9, (byte)'\n', (byte)'B', (byte)'y', (byte)'e' }; // two lines in Windows-1252
        var imported = await new PlainTextImporter().ReadAsync(new MemoryStream(bytes), "notes.txt", Defaults);
        Assert.Equal("Chapter:notes", Shape(imported.Body));
        Assert.Equal("Café\nBye", Text(imported.Body[0]));
    }

    // ---------------------------------------------------------------- RTF

    [Fact]
    public void RtfBecomesFormattedParagraphs()
    {
        var blocks = TextFiles.RtfToBlocks(@"{\rtf1\ansi\deff0{\fonttbl{\f0 Times;}}\pard Plain {\b bold} and {\i italic} caf\'e9\par\pard\qc Centered\par}");
        Assert.Equal(2, blocks.Count);
        Assert.Contains(blocks[0].Children, n => n.Text == "bold" && n.HasMark(Pm.Bold));
        Assert.Contains(blocks[0].Children, n => n.Text == "italic" && n.HasMark(Pm.Italic));
        Assert.Contains("café", blocks[0].InnerText());
        Assert.Equal("center", blocks[1].Attr("textAlign"));
    }

    // ---------------------------------------------------------------- Word

    [Fact]
    public async Task WordUsesHeadingStylesTitleListsQuotesAndRunFormatting()
    {
        using var file = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(file, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.AddNewPart<StyleDefinitionsPart>().Styles = new Styles(
                StyleDef("Title", "Title"), StyleDef("Heading1", "heading 1"), StyleDef("Heading2", "heading 2"),
                StyleDef("ChapterTitle", "Chapter Title", basedOn: "Heading1"), StyleDef("Quote", "Quote"));
            main.AddNewPart<NumberingDefinitionsPart>().Numbering = new Numbering(
                new AbstractNum(new Level(new NumberingFormat { Val = NumberFormatValues.Decimal }) { LevelIndex = 0 }) { AbstractNumberId = 5 },
                new NumberingInstance(new AbstractNumId { Val = 5 }) { NumberID = 9 });
            main.Document = new Document(new Body(
                Para("Title", "My Word Book"),
                Para("ChapterTitle", "First"),
                Para("Heading2", "Opening"),
                new Paragraph(new Run(new Text("Plain ") { Space = SpaceProcessingModeValues.Preserve }),
                    new Run(new RunProperties(new Bold()), new Text("strong")),
                    new Run(new RunProperties(new Italic(), new Underline { Val = UnderlineValues.Single }), new Text(" slanted")),
                    new DeletedRun(new Run(new DeletedText("removed")))),
                new Paragraph(new ParagraphProperties(new NumberingProperties(new NumberingLevelReference { Val = 0 }, new NumberingId { Val = 9 })), new Run(new Text("item one"))),
                new Paragraph(new ParagraphProperties(new NumberingProperties(new NumberingLevelReference { Val = 0 }, new NumberingId { Val = 9 })), new Run(new Text("item two"))),
                Para("Quote", "A wise saying"),
                Para("Heading2", "Closing"),
                new Paragraph(new ParagraphProperties(new Justification { Val = JustificationValues.Center }), new Run(new Text("The end"))),
                new Paragraph(new ParagraphProperties(new OutlineLevel { Val = 0 }), new Run(new Text("Second")))));
        }

        file.Position = 0;
        var imported = await new WordImporter().ReadAsync(file, "book.docx", Defaults);
        Assert.Equal("My Word Book", imported.Title);
        Assert.Equal("Chapter:First | -Scene:Opening | -Scene:Closing | Chapter:Second", Shape(imported.Body));

        var opening = imported.Body[0].Children[0].Blocks;
        Assert.Equal(["paragraph", "orderedList", "blockquote"], opening.Select(b => b.Type));
        Assert.Equal("Plain strong slanted", opening[0].InnerText());
        Assert.Contains(opening[0].Children, n => n.Text == "strong" && n.HasMark(Pm.Bold));
        Assert.Contains(opening[0].Children, n => n.Text == " slanted" && n.HasMark(Pm.Italic) && n.HasMark(Pm.Underline));
        Assert.Equal(2, opening[1].Children.Count);
        Assert.Equal("center", imported.Body[0].Children[1].Blocks[0].Attr("textAlign"));
    }

    private static Style StyleDef(string id, string name, string? basedOn = null)
    {
        var style = new Style(new StyleName { Val = name }) { StyleId = id, Type = StyleValues.Paragraph };
        if (basedOn is not null)
        {
            style.Append(new BasedOn { Val = basedOn });
        }

        return style;
    }

    private static Paragraph Para(string style, string text) =>
        new(new ParagraphProperties(new ParagraphStyleId { Val = style }), new Run(new Text(text)));

    // ---------------------------------------------------------------- Scrivener

    [Fact]
    public async Task ScrivenerMapsTheDraftResearchSynopsesAndNotes()
    {
        var zip = ScrivenerZip("My Novel", """
            <?xml version="1.0" encoding="UTF-8"?>
            <ScrivenerProject Version="2.0">
              <Binder>
                <BinderItem UUID="D" Type="DraftFolder"><Title>Draft</Title><Children>
                  <BinderItem UUID="C1" Type="Folder"><Title>Chapter One</Title><Children>
                    <BinderItem UUID="S1" Type="Text"><Title>Arrival</Title></BinderItem>
                    <BinderItem UUID="S2" Type="Text"><Title>Night</Title></BinderItem>
                  </Children></BinderItem>
                  <BinderItem UUID="C2" Type="Text"><Title>Chapter Two</Title></BinderItem>
                </Children></BinderItem>
                <BinderItem UUID="R" Type="ResearchFolder"><Title>Research</Title><Children>
                  <BinderItem UUID="R1" Type="Text"><Title>Lighthouses</Title></BinderItem>
                  <BinderItem UUID="R2" Type="PDF"><Title>Tide tables</Title></BinderItem>
                  <BinderItem UUID="R3" Type="WebArchive"><Title>Saved page</Title></BinderItem>
                </Children></BinderItem>
                <BinderItem UUID="T" Type="TrashFolder"><Title>Trash</Title><Children>
                  <BinderItem UUID="X" Type="Text"><Title>Deleted</Title></BinderItem>
                </Children></BinderItem>
              </Binder>
            </ScrivenerProject>
            """, new Dictionary<string, byte[]>
        {
            ["Files/Data/S1/content.rtf"] = Rtf(@"The boat {\b landed}."),
            ["Files/Data/S1/synopsis.txt"] = Encoding.UTF8.GetBytes("She arrives."),
            ["Files/Data/S1/notes.rtf"] = Rtf("Check the ferry timetable."),
            ["Files/Data/C2/content.rtf"] = Rtf(@"Morning.\par #\par Evening."),
            ["Files/Data/R1/content.rtf"] = Rtf("Built in 1890."),
            ["Files/Data/R2/content.pdf"] = "%PDF-1.4 fake"u8.ToArray(),
            ["Files/Data/X/content.rtf"] = Rtf("gone"),
        });

        var imported = await new ScrivenerImporter().ReadAsync(zip, "My Novel.zip", Defaults);
        Assert.Equal("My Novel", imported.Title);
        Assert.Equal("Chapter:Chapter One | -Scene:Arrival | -Scene:Night | Chapter:Chapter Two | -Scene:Scene 1 | -Scene:Scene 2", Shape(imported.Body));

        var arrival = imported.Body[0].Children[0];
        Assert.Equal("The boat landed.", Text(arrival));
        Assert.Equal("She arrives.", arrival.Summary);
        Assert.Equal("Check the ferry timetable.", Pm.PlainText(arrival.Notes!));
        Assert.Equal("Evening.", Text(imported.Body[1].Children[1]));

        Assert.Equal(["Note:Lighthouses", "Pdf:Tide tables"], imported.Research.Select(r => $"{r.Kind}:{r.Title}"));
        Assert.Equal("Tide tables.pdf", imported.Research[1].FileName);
        Assert.Contains(imported.Warnings, w => w.Contains("1 research item"));
    }

    [Fact]
    public async Task ScrivenerTwoLayoutAndPartsAreSupported()
    {
        var zip = ScrivenerZip("Old", """
            <ScrivenerProject><Binder>
              <BinderItem ID="0" Type="DraftFolder"><Children>
                <BinderItem ID="1" Type="Folder"><Title>Part I</Title><Children>
                  <BinderItem ID="2" Type="Folder"><Title>Ch 1</Title><Children>
                    <BinderItem ID="3" Type="Text"><Title>Sc 1</Title></BinderItem>
                  </Children></BinderItem>
                </Children></BinderItem>
              </Children></BinderItem>
            </Binder></ScrivenerProject>
            """, new Dictionary<string, byte[]> { ["Files/Docs/3.rtf"] = Rtf("Version two text."), ["Files/Docs/3_synopsis.txt"] = "Old synopsis"u8.ToArray() });

        var imported = await new ScrivenerImporter().ReadAsync(zip, "old.zip", Defaults);
        Assert.Equal("Part:Part I | -Chapter:Ch 1 | --Scene:Sc 1", Shape(imported.Body));
        Assert.Equal("Version two text.", Text(imported.Body[0].Children[0].Children[0]));
        Assert.Equal("Old synopsis", imported.Body[0].Children[0].Children[0].Summary);
    }

    [Fact]
    public async Task ScrivenerZipsWithBackslashPathsAreRead()
    {
        // Windows PowerShell's Compress-Archive writes entry names with backslashes.
        var zip = ScrivenerZip("Win", """
            <ScrivenerProject><Binder>
              <BinderItem UUID="D" Type="DraftFolder"><Children>
                <BinderItem UUID="S" Type="Text"><Title>Only</Title></BinderItem>
              </Children></BinderItem>
            </Binder></ScrivenerProject>
            """, new Dictionary<string, byte[]> { ["Files/Data/S/content.rtf"] = Rtf("Backslashed.") }, separator: '\\');

        var imported = await new ScrivenerImporter().ReadAsync(zip, "win.zip", Defaults);
        Assert.Equal("Backslashed.", Text(imported.Body[0]));
    }

    [Fact]
    public async Task AZipWithoutAScrivenerProjectIsRejectedClearly()
    {
        using var file = new MemoryStream();
        using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(archive.CreateEntry("readme.txt").Open());
            writer.Write("hello");
        }

        file.Position = 0;
        var error = await Assert.ThrowsAsync<AppValidationException>(() => new ScrivenerImporter().ReadAsync(file, "x.zip", Defaults));
        Assert.Contains(".scriv", error.Message);
    }

    internal static MemoryStream ScrivenerZip(string name, string scrivx, Dictionary<string, byte[]> files, char separator = '/')
    {
        var file = new MemoryStream();
        using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, byte[] data)
            {
                using var stream = archive.CreateEntry(path.Replace('/', separator)).Open();
                stream.Write(data);
            }

            Add($"{name}.scriv/{name}.scrivx", Encoding.UTF8.GetBytes(scrivx.TrimStart()));
            foreach (var (path, data) in files)
            {
                Add($"{name}.scriv/{path}", data);
            }
        }

        file.Position = 0;
        return file;
    }

    internal static byte[] Rtf(string body) => Encoding.ASCII.GetBytes($@"{{\rtf1\ansi\deff0{{\fonttbl{{\f0 Times;}}}}\pard {body}\par}}");

    // ---------------------------------------------------------------- model

    [Fact]
    public void DocumentsRoundTripThroughJsonAndGiveEditorStylePlainText()
    {
        var blocks = new List<PmNode>
        {
            Pm.Heading(2, "Title"),
            Pm.Paragraph([Pm.Text("a "), Pm.Text("b", [Pm.Bold, Pm.Italic]), Pm.HardBreak(), Pm.Text("c")], "center"),
            Pm.BulletList([Pm.ListItem([Pm.Paragraph("x")]), Pm.ListItem([Pm.Paragraph("y")])]),
        };
        var json = Pm.ToJson(blocks);
        var parsed = Pm.Blocks(json);
        Assert.Equal(json, Pm.ToJson(parsed));
        Assert.Equal("Title\na b\nc\nx\ny", Pm.PlainText(parsed));
        Assert.Empty(Pm.Blocks("not json"));
        Assert.Empty(Pm.Blocks(""));
    }

    [Fact]
    public void InlineBuilderMergesRunsAndTrimsTheEnds()
    {
        var builder = new PmInlineBuilder();
        builder.Add("  Hello ", []);
        builder.Add("big ", [Pm.Bold]);
        builder.Add("world  ", [Pm.Bold]);
        builder.AddBreak();
        var inlines = builder.Take();
        Assert.Equal(2, inlines.Count);
        Assert.Equal("Hello ", inlines[0].Text);
        Assert.Equal("big world", inlines[1].Text);
        Assert.True(builder.IsEmpty);
    }

    [Fact]
    public void ResearchKindsFollowContentTypes()
    {
        Assert.Equal(ResearchKind.Pdf, Application.Research.ResearchService.KindFor("application/pdf"));
        Assert.Equal(ResearchKind.Image, Application.Research.ResearchService.KindFor("image/png"));
        Assert.Equal(ResearchKind.File, Application.Research.ResearchService.KindFor("application/octet-stream"));
    }
}
