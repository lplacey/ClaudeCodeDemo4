using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;
using PdfSharp.Pdf.IO;
using TomeFoundry.Application.Export;
using TomeFoundry.Application.Formats;
using TomeFoundry.Application.Import;
using TomeFoundry.Infrastructure.Formats;

namespace TomeFoundry.Tests;

/// <summary>DOCX, PDF, Markdown, plain-text and RTF export, including round trips back through the importers.</summary>
public sealed class ExportFormatTests
{
    /// <summary>Title page, a part with two chapters, scenes separated by a break, and a back-matter page.</summary>
    internal static CompiledManuscript Sample()
    {
        var manuscript = new CompiledManuscript { Title = "The Tide", Author = "Ann Writer" };
        manuscript.Items.AddRange(
        [
            new CompiledItem(CompiledKind.TitlePage, Title: "The Tide"),
            new CompiledItem(CompiledKind.Heading, 1, "Part One", PageBreakBefore: true),
            new CompiledItem(CompiledKind.Heading, 2, "Arrival", PageBreakBefore: true),
            new CompiledItem(CompiledKind.Text, Blocks:
            [
                Pm.Paragraph([Pm.Text("She saw the "), Pm.Text("lighthouse", [Pm.Bold]), Pm.Text(" and "), Pm.Text("waited", [Pm.Italic, Pm.Underline]), Pm.Text(".")]),
                Pm.Paragraph([Pm.Text("Café & crème — “quoted” {braces} \\ *stars* #hash")]),
                Pm.BulletList([Pm.ListItem([Pm.Paragraph("rope")]), Pm.ListItem([Pm.Paragraph("lamp")])]),
                Pm.Blockquote([Pm.Paragraph("Beware the tide.")]),
            ]),
            new CompiledItem(CompiledKind.SceneBreak),
            new CompiledItem(CompiledKind.Text, Blocks: [Pm.Paragraph("Night fell."), Pm.OrderedList([Pm.ListItem([Pm.Paragraph("first")])], start: 4)]),
            new CompiledItem(CompiledKind.Heading, 2, "Departure", PageBreakBefore: true),
            new CompiledItem(CompiledKind.Text, Blocks: [Pm.Paragraph([Pm.Text("Gone "), Pm.Text("now", [Pm.Strike, Pm.Highlight])], "center")]),
            new CompiledItem(CompiledKind.Heading, 2, "About the Author", PageBreakBefore: true),
            new CompiledItem(CompiledKind.Text, Blocks: [Pm.Paragraph("Ann lives by the sea.")]),
        ]);
        return manuscript;
    }

    [Fact]
    public async Task DocxIsValidUsesHeadingStylesAndImportsBackWithTheSameStructure()
    {
        var bytes = new DocxExporter().Write(Sample());
        using (var doc = WordprocessingDocument.Open(new MemoryStream(bytes), false))
        {
            var errors = new OpenXmlValidator().Validate(doc).Select(e => $"{e.Path?.XPath}: {e.Description}").ToList();
            Assert.Empty(errors);
            var body = doc.MainDocumentPart!.Document!.Body!;
            var styled = body.Elements<Paragraph>().Select(p => (p.ParagraphProperties?.ParagraphStyleId?.Val?.Value, p.InnerText)).ToList();
            Assert.Contains(("Title", "The Tide"), styled);
            Assert.Contains(("Heading1", "Part One"), styled);
            Assert.Contains(("Heading2", "Arrival"), styled);
            Assert.Contains(("SceneBreak", "* * *"), styled);
            Assert.Equal("The Tide", doc.PackageProperties.Title);
            var chapter = body.Elements<Paragraph>().First(p => p.InnerText == "Arrival");
            Assert.NotNull(chapter.ParagraphProperties!.PageBreakBefore);
            Assert.Contains(body.Descendants<Run>(), r => r.InnerText == "lighthouse" && r.RunProperties?.Bold is not null);
        }

        var imported = await new WordImporter().ReadAsync(new MemoryStream(bytes), "x.docx", new ImportOptions());
        Assert.Equal("The Tide", imported.Title);
        Assert.Equal(
            "Part:Part One | -Chapter:Arrival | --Scene:Scene 1 | --Scene:Scene 2 | -Chapter:Departure | -Chapter:About the Author",
            ImportFormatTests.Shape(imported.Body));
        var firstScene = imported.Body[0].Children[0].Children[0].Blocks;
        Assert.Contains(firstScene[0].Children, n => n.Text == "lighthouse" && n.HasMark(Pm.Bold));
        Assert.Contains(firstScene, b => b.Type == "bulletList");
        Assert.Contains(firstScene, b => b.Type == "blockquote");
    }

    [Fact]
    public void PdfHasEveryPageAndEmbedsTheBundledFont()
    {
        var bytes = new PdfExporter().Write(Sample());
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
        using var pdf = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import);
        Assert.Equal(5, pdf.PageCount); // title page, part, two chapters, about the author
        Assert.Contains("Literata", Encoding.Latin1.GetString(bytes));
    }

    [Fact]
    public async Task MarkdownEscapesTextKeepsMarksAndImportsBack()
    {
        var markdown = MarkdownExporter.Render(Sample());
        Assert.StartsWith("---\ntitle: \"The Tide\"\nauthor: \"Ann Writer\"\n---\n", markdown);
        Assert.Contains("\n# Part One\n", markdown);
        Assert.Contains("\n## Arrival\n", markdown);
        Assert.Contains("She saw the **lighthouse** and *waited*.", markdown);
        Assert.Contains(@"{braces} \\ \*stars\* \#hash", markdown);
        Assert.Contains("- rope\n- lamp", markdown);
        Assert.Contains("> Beware the tide.", markdown);
        Assert.Contains("4. first", markdown);
        Assert.Contains("~~==now==~~", markdown);

        var imported = await new MarkdownImporter().ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(markdown)), "x.md", new ImportOptions());
        Assert.Equal("The Tide", imported.Title);
        Assert.Equal("Ann Writer", imported.Author);
        Assert.Equal(
            "Part:Part One | -Chapter:Arrival | --Scene:Scene 1 | --Scene:Scene 2 | -Chapter:Departure | -Chapter:About the Author",
            ImportFormatTests.Shape(imported.Body));
        var text = Pm.PlainText(imported.Body[0].Children[0].Children[0].Blocks);
        Assert.Contains("Café & crème — “quoted” {braces} \\ *stars* #hash", text);
    }

    [Fact]
    public void PlainTextHasTitleChaptersAndSceneBreaks()
    {
        var text = Encoding.UTF8.GetString(new PlainTextExporter().Write(Sample())).ReplaceLineEndings("\n");
        Assert.StartsWith("The Tide\n\nby Ann Writer\n\n\nPart One\n\n\nArrival\n\nShe saw the lighthouse and waited.", text);
        Assert.Contains("- rope\n\n- lamp", text);
        Assert.Contains("    Beware the tide.", text);
        Assert.Contains("\n* * *\n", text);
        Assert.Contains("4. first", text);
    }

    [Fact]
    public void RtfIsAsciiWithUnicodeEscapesAndReadsBack()
    {
        var bytes = new RtfExporter().Write(Sample());
        var rtf = Encoding.ASCII.GetString(bytes);
        Assert.StartsWith(@"{\rtf1\ansi", rtf);
        Assert.Contains(@"\u233?", rtf);  // é
        Assert.Contains(@"\{braces\} \\", rtf);
        Assert.Contains(@"\pagebb", rtf);
        Assert.All(bytes, b => Assert.True(b < 128));

        var blocks = TextFiles.RtfToBlocks(rtf);
        var all = Pm.PlainText(blocks);
        Assert.Contains("She saw the lighthouse and waited.", all);
        Assert.Contains("Café & crème — “quoted” {braces} \\ *stars* #hash", all);
        Assert.Contains(blocks.SelectMany(b => b.Children), n => n.Text == "lighthouse" && n.HasMark(Pm.Bold));
    }

    [Fact]
    public void FileNamesAreSafeOnEveryPlatform()
    {
        Assert.Equal("My Book Draft 2", ExportService.SafeFileName("My: Book/Draft *2*"));
        Assert.Equal("Manuscript", ExportService.SafeFileName("???"));
        Assert.Equal("Dots", ExportService.SafeFileName("Dots..."));
    }
}
