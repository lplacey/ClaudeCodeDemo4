using System.Text;
using TomeFoundry.Application.Export;
using TomeFoundry.Application.Formats;

namespace TomeFoundry.Infrastructure.Formats;

/// <summary>
/// RTF export (catalog 13.8), in standard manuscript layout: Times New Roman 12 pt, double spaced, first-line indents,
/// headings with outline levels (so Word's navigation pane and re-import see them), page breaks before chapters.
/// </summary>
public sealed class RtfExporter : IManuscriptExporter
{
    private const string Body = @"\pard\plain\s0\ql\sl480\slmult1\fi720\f0\fs24 ";

    public ExportFormat Format => ExportFormat.Rtf;

    public string Extension => ".rtf";

    public string ContentType => "application/rtf";

    public byte[] Write(CompiledManuscript manuscript)
    {
        var rtf = new StringBuilder();
        rtf.Append(@"{\rtf1\ansi\ansicpg1252\deff0\deflang1033")
            .Append(@"{\fonttbl{\f0\froman\fcharset0 Times New Roman;}}")
            .Append(@"{\colortbl;\red0\green0\blue0;\red255\green255\blue0;}")
            .Append(@"{\stylesheet{\s0 Normal;}{\s1\outlinelevel0 heading 1;}{\s2\outlinelevel1 heading 2;}{\s3\outlinelevel2 heading 3;}")
            .Append(@"{\s4\outlinelevel3 heading 4;}{\s5\outlinelevel4 heading 5;}{\s6\outlinelevel5 heading 6;}}")
            .Append(@"{\info{\title ").Append(Escape(manuscript.Title)).Append('}');
        if (!string.IsNullOrWhiteSpace(manuscript.Author))
        {
            rtf.Append(@"{\author ").Append(Escape(manuscript.Author)).Append('}');
        }

        rtf.Append('}')
            .Append(@"\paperw12240\paperh15840\margl1440\margr1440\margt1440\margb1440\widowctrl")
            .Append(@"{\footer\pard\qc\f0\fs20{\field{\*\fldinst PAGE}{\fldrslt 1}}\par}")
            .Append('\n');

        var pendingBreak = false;
        foreach (var item in manuscript.Items)
        {
            var pageBreak = pendingBreak || item.PageBreakBefore ? @"\pagebb" : "";
            pendingBreak = false;
            switch (item.Kind)
            {
                case CompiledKind.TitlePage:
                    rtf.Append(@"\pard\plain\qc\sb4320\sa240\f0\fs48\b ").Append(Escape(manuscript.Title)).Append(@"\b0\par").Append('\n');
                    if (!string.IsNullOrWhiteSpace(manuscript.Author))
                    {
                        rtf.Append(@"\pard\plain\qc\f0\fs28 by ").Append(Escape(manuscript.Author)).Append(@"\par").Append('\n');
                    }

                    pendingBreak = true;
                    break;
                case CompiledKind.Heading:
                    Heading(rtf, item.Level, item.Title ?? "", pageBreak);
                    break;
                case CompiledKind.SceneBreak:
                    rtf.Append(@"\pard\plain\qc\sb240\sa240\f0\fs24 ").Append(ExportText.SceneBreak.Replace("*", @"\'2a")).Append(@"\par").Append('\n');
                    break;
                case CompiledKind.Text:
                    var first = true;
                    foreach (var block in item.Blocks ?? [])
                    {
                        Block(rtf, block, leftIndent: 0, first && pageBreak.Length > 0);
                        first = false;
                    }

                    break;
            }
        }

        rtf.Append('}');
        return Encoding.ASCII.GetBytes(rtf.ToString());
    }

    private static void Heading(StringBuilder rtf, int level, string title, string pageBreak, bool inText = false)
    {
        var size = level switch { 1 => 40, 2 => 32, 3 => 28, _ => 24 };
        var align = level <= 2 && !inText ? @"\qc" : @"\ql";
        rtf.Append($@"\pard\plain\s{level}\outlinelevel{level - 1}{pageBreak}{align}\keepn\sb480\sa240\f0\fs{size}\b ")
            .Append(Escape(title)).Append(@"\b0\par").Append('\n');
    }

    private static void Block(StringBuilder rtf, PmNode block, int leftIndent, bool pageBreak)
    {
        var breakBefore = pageBreak ? @"\pagebb" : "";
        switch (block.Type)
        {
            case "paragraph":
                rtf.Append(Body).Append(breakBefore).Append(Align(block));
                if (leftIndent > 0)
                {
                    rtf.Append($@"\li{leftIndent}\ri{leftIndent}\fi0");
                }

                Inlines(rtf, block);
                rtf.Append(@"\par").Append('\n');
                break;
            case "heading":
                Heading(rtf, Math.Min(block.IntAttr("level", 1) + 3, 6), block.InnerText(), breakBefore, inText: true);
                break;
            case "blockquote":
                foreach (var child in block.Children)
                {
                    Block(rtf, child, leftIndent + 720, pageBreak);
                    pageBreak = false;
                }

                break;
            case "bulletList" or "orderedList":
                var number = block.IntAttr("start", 1);
                foreach (var item in block.Children)
                {
                    var marker = block.Type == "bulletList" ? @"\'95" : $"{number++}.";
                    var first = true;
                    foreach (var child in item.Children)
                    {
                        rtf.Append(Body).Append(breakBefore).Append($@"\li{leftIndent + 720}\fi-360 ");
                        breakBefore = "";
                        if (first)
                        {
                            rtf.Append(marker).Append(@"\tab ");
                            first = false;
                        }

                        Inlines(rtf, child);
                        rtf.Append(@"\par").Append('\n');
                    }
                }

                break;
            case "horizontalRule":
                rtf.Append(@"\pard\plain\qc\sb240\sa240\f0\fs24 \'2a \'2a \'2a\par").Append('\n');
                break;
            default:
                foreach (var child in block.Children)
                {
                    Block(rtf, child, leftIndent, pageBreak);
                    pageBreak = false;
                }

                break;
        }
    }

    private static string Align(PmNode block) => block.Attr("textAlign") switch
    {
        "center" => @"\qc",
        "right" => @"\qr",
        "justify" => @"\qj",
        _ => "",
    };

    private static void Inlines(StringBuilder rtf, PmNode block)
    {
        rtf.Append(' ');
        foreach (var node in block.Children)
        {
            if (node.Type == "hardBreak")
            {
                rtf.Append(@"\line ");
                continue;
            }

            if (node.Text is not { Length: > 0 } text)
            {
                continue;
            }

            var codes = new StringBuilder();
            if (node.HasMark(Pm.Bold))
            {
                codes.Append(@"\b");
            }

            if (node.HasMark(Pm.Italic))
            {
                codes.Append(@"\i");
            }

            if (node.HasMark(Pm.Underline))
            {
                codes.Append(@"\ul");
            }

            if (node.HasMark(Pm.Strike))
            {
                codes.Append(@"\strike");
            }

            if (node.HasMark(Pm.Highlight))
            {
                codes.Append(@"\highlight2");
            }

            if (codes.Length > 0)
            {
                rtf.Append('{').Append(codes).Append(' ').Append(Escape(text)).Append('}');
            }
            else
            {
                rtf.Append(Escape(text));
            }
        }
    }

    /// <summary>Escapes RTF control characters; anything outside ASCII is written as a \uN Unicode escape.</summary>
    internal static string Escape(string text)
    {
        var output = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            switch (c)
            {
                case '\\' or '{' or '}':
                    output.Append('\\').Append(c);
                    break;
                case '\t':
                    output.Append(@"\tab ");
                    break;
                case '\n':
                    output.Append(@"\line ");
                    break;
                case '\r':
                    break;
                case < ' ':
                    break;
                case > '~':
                    output.Append(@"\u").Append((short)c).Append('?');
                    break;
                default:
                    output.Append(c);
                    break;
            }
        }

        return output.ToString();
    }
}
