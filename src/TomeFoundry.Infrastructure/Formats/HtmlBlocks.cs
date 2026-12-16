using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using TomeFoundry.Application.Formats;

namespace TomeFoundry.Infrastructure.Formats;

/// <summary>
/// Converts HTML to editor blocks: paragraphs, headings, block quotes, lists, rules, and bold/italic/underline/strike/
/// highlight from tags or inline styles. Used for RTF (through RtfPipe's HTML output) and, in Phase 2, HTML import.
/// </summary>
internal static partial class HtmlBlocks
{
    private static readonly HashSet<string> BlockTags =
    [
        "p", "div", "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "ul", "ol", "li", "hr", "pre", "table", "thead", "tbody",
        "tfoot", "tr", "td", "th", "section", "article", "header", "footer", "main", "aside", "nav", "figure", "body", "dl", "dt", "dd",
    ];

    private static readonly HashSet<string> SkippedTags = ["script", "style", "head", "title", "img", "svg", "object", "iframe", "noscript"];

    public static List<PmNode> Convert(string html)
    {
        var document = new HtmlParser().ParseDocument(html);
        var blocks = new List<PmNode>();
        if (document.Body is { } body)
        {
            Container(body.ChildNodes, blocks);
        }

        return blocks;
    }

    private static void Container(INodeList nodes, List<PmNode> output, string? align = null)
    {
        var inline = new PmInlineBuilder();
        void Flush()
        {
            if (!inline.IsEmpty)
            {
                var content = inline.Take();
                if (content.Count > 0)
                {
                    output.Add(Pm.Paragraph(content, align));
                }
            }
        }

        foreach (var node in nodes)
        {
            if (node is IElement element && BlockTags.Contains(element.LocalName))
            {
                Flush();
                Block(element, output);
            }
            else
            {
                Inline(node, inline, []);
            }
        }

        Flush();
    }

    private static void Block(IElement element, List<PmNode> output)
    {
        switch (element.LocalName)
        {
            case "p" or "dt" or "dd":
                if (element.Children.Any(c => BlockTags.Contains(c.LocalName)))
                {
                    Container(element.ChildNodes, output, AlignOf(element));
                }
                else
                {
                    output.Add(Pm.Paragraph(InlineOf(element), AlignOf(element)));
                }

                break;
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                output.Add(Pm.Heading(Math.Min(element.LocalName[1] - '0', 3), InlineOf(element), AlignOf(element)));
                break;
            case "blockquote":
                var quoted = new List<PmNode>();
                Container(element.ChildNodes, quoted);
                output.Add(Pm.Blockquote(quoted));
                break;
            case "ul" or "ol":
                var items = new List<PmNode>();
                foreach (var child in element.Children)
                {
                    var content = new List<PmNode>();
                    Container(child.ChildNodes, content);
                    items.Add(Pm.ListItem(content));
                }

                if (items.Count > 0)
                {
                    output.Add(element.LocalName == "ol"
                        ? Pm.OrderedList(items, int.TryParse(element.GetAttribute("start"), out var start) ? start : 1)
                        : Pm.BulletList(items));
                }

                break;
            case "hr":
                output.Add(Pm.HorizontalRule());
                break;
            case "pre":
                foreach (var line in element.TextContent.ReplaceLineEndings("\n").Split('\n'))
                {
                    output.Add(Pm.Paragraph(line));
                }

                break;
            default:
                Container(element.ChildNodes, output, AlignOf(element));
                break;
        }
    }

    private static List<PmNode> InlineOf(IElement element)
    {
        var builder = new PmInlineBuilder();
        foreach (var child in element.ChildNodes)
        {
            Inline(child, builder, []);
        }

        return builder.Take();
    }

    private static void Inline(INode node, PmInlineBuilder builder, IReadOnlyList<string> marks)
    {
        switch (node)
        {
            case IText text:
                var value = Whitespace().Replace(text.Data, " ");
                if (value.Length > 0 && !(builder.IsEmpty && string.IsNullOrWhiteSpace(value)))
                {
                    builder.Add(value, marks);
                }

                break;
            case IElement { LocalName: "br" }:
                builder.AddBreak();
                break;
            case IElement element when !SkippedTags.Contains(element.LocalName):
                var inner = marks.Concat(MarksOf(element)).ToList();
                foreach (var child in element.ChildNodes)
                {
                    Inline(child, builder, inner);
                }

                break;
        }
    }

    private static IEnumerable<string> MarksOf(IElement element)
    {
        switch (element.LocalName)
        {
            case "b" or "strong":
                yield return Pm.Bold;
                break;
            case "i" or "em" or "cite":
                yield return Pm.Italic;
                break;
            case "u" or "ins":
                yield return Pm.Underline;
                break;
            case "s" or "strike" or "del":
                yield return Pm.Strike;
                break;
            case "mark":
                yield return Pm.Highlight;
                break;
        }

        var style = element.GetAttribute("style");
        if (string.IsNullOrEmpty(style))
        {
            yield break;
        }

        var declarations = Declarations(style);
        if (declarations.TryGetValue("font-weight", out var weight) && (weight is "bold" or "bolder" || int.TryParse(weight, out var w) && w >= 600))
        {
            yield return Pm.Bold;
        }

        if (declarations.TryGetValue("font-style", out var fontStyle) && fontStyle is "italic" or "oblique")
        {
            yield return Pm.Italic;
        }

        if (declarations.TryGetValue("text-decoration", out var decoration) || declarations.TryGetValue("text-decoration-line", out decoration))
        {
            if (decoration.Contains("underline", StringComparison.Ordinal))
            {
                yield return Pm.Underline;
            }

            if (decoration.Contains("line-through", StringComparison.Ordinal))
            {
                yield return Pm.Strike;
            }
        }

        if ((declarations.TryGetValue("background-color", out var background) || declarations.TryGetValue("background", out background))
            && background is not ("transparent" or "none" or "white" or "#fff" or "#ffffff" or "inherit" or "initial"))
        {
            yield return Pm.Highlight;
        }
    }

    private static string? AlignOf(IElement element)
    {
        var align = element.GetAttribute("align")?.ToLowerInvariant();
        if (element.GetAttribute("style") is { Length: > 0 } style && Declarations(style).TryGetValue("text-align", out var styleAlign))
        {
            align = styleAlign;
        }

        return align switch
        {
            "center" => "center",
            "right" or "end" => "right",
            "justify" => "justify",
            _ => null,
        };
    }

    private static Dictionary<string, string> Declarations(string style)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var declaration in style.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = declaration.IndexOf(':');
            if (colon > 0)
            {
                result[declaration[..colon].Trim()] = declaration[(colon + 1)..].Trim().ToLowerInvariant();
            }
        }

        return result;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
