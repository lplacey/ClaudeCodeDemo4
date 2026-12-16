using System.Text;
using System.Text.RegularExpressions;
using TomeFoundry.Application.Export;
using TomeFoundry.Application.Formats;

namespace TomeFoundry.Infrastructure.Formats;

/// <summary>
/// Markdown export (catalog 13.6): YAML front matter with the title and author, "#" parts, "##" chapters, "###" scenes,
/// "* * *" scene breaks. Bold, italic, ~~strike~~ and ==highlight== are kept; Markdown has no underline.
/// </summary>
public sealed partial class MarkdownExporter : IManuscriptExporter
{
    public ExportFormat Format => ExportFormat.Markdown;

    public string Extension => ".md";

    public string ContentType => "text/markdown; charset=utf-8";

    public byte[] Write(CompiledManuscript manuscript) => Encoding.UTF8.GetBytes(Render(manuscript));

    internal static string Render(CompiledManuscript manuscript)
    {
        var output = new StringBuilder();
        output.Append("---\n").Append("title: ").Append(Yaml(manuscript.Title)).Append('\n');
        if (!string.IsNullOrWhiteSpace(manuscript.Author))
        {
            output.Append("author: ").Append(Yaml(manuscript.Author)).Append('\n');
        }

        output.Append("---\n");
        foreach (var item in manuscript.Items)
        {
            switch (item.Kind)
            {
                case CompiledKind.Heading:
                    output.Append('\n').Append(new string('#', item.Level)).Append(' ').Append(Escape(item.Title ?? "", lineStart: false)).Append('\n');
                    break;
                case CompiledKind.SceneBreak:
                    output.Append('\n').Append(ExportText.SceneBreak).Append('\n');
                    break;
                case CompiledKind.Text:
                    foreach (var block in item.Blocks ?? [])
                    {
                        var text = Block(block);
                        if (text.Length > 0)
                        {
                            output.Append('\n').Append(text).Append('\n');
                        }
                    }

                    break;
            }
        }

        return output.ToString();
    }

    private static string Block(PmNode block) => block.Type switch
    {
        "paragraph" => Inline(block),
        "heading" => $"{new string('#', Math.Min(block.IntAttr("level", 1) + 3, 6))} {Inline(block)}",
        "blockquote" => Prefix(string.Join("\n\n", block.Children.Select(Block).Where(t => t.Length > 0)), "> ", "> "),
        "bulletList" => string.Join('\n', block.Children.Select(item => Prefix(ListItem(item), "- ", "  "))),
        "orderedList" => string.Join('\n', block.Children.Select((item, i) =>
        {
            var marker = $"{block.IntAttr("start", 1) + i}. ";
            return Prefix(ListItem(item), marker, new string(' ', marker.Length));
        })),
        "horizontalRule" => ExportText.SceneBreak,
        _ => string.Join("\n\n", block.Children.Select(Block).Where(t => t.Length > 0)),
    };

    private static string ListItem(PmNode item) => string.Join("\n\n", item.Children.Select(Block).Where(t => t.Length > 0));

    private static string Prefix(string text, string first, string rest)
    {
        var lines = text.Split('\n');
        return string.Join('\n', lines.Select((line, i) => (i == 0 ? first : line.Length == 0 && rest.Trim().Length == 0 ? "" : rest) + line));
    }

    private static string Inline(PmNode block)
    {
        var output = new StringBuilder();
        foreach (var node in block.Children)
        {
            if (node.Type == "hardBreak")
            {
                output.Append("\\\n");
                continue;
            }

            var text = node.Text ?? "";
            if (text.Trim().Length == 0)
            {
                output.Append(text);
                continue;
            }

            var core = text.Trim();
            var lead = text[..text.IndexOf(core, StringComparison.Ordinal)];
            var trail = text[(lead.Length + core.Length)..];
            var markers = new StringBuilder();
            if (node.HasMark(Pm.Bold))
            {
                markers.Append("**");
            }

            if (node.HasMark(Pm.Italic))
            {
                markers.Append('*');
            }

            if (node.HasMark(Pm.Strike))
            {
                markers.Append("~~");
            }

            if (node.HasMark(Pm.Highlight))
            {
                markers.Append("==");
            }

            var open = markers.ToString();
            var close = new string(open.Reverse().ToArray());
            output.Append(lead).Append(open).Append(Escape(core, lineStart: false)).Append(close).Append(trail);
        }

        return Escape(output.ToString(), lineStart: true);
    }

    /// <summary>Escapes Markdown punctuation in text, and block markers at the start of a paragraph.</summary>
    private static string Escape(string text, bool lineStart)
    {
        if (lineStart)
        {
            return LineStartMarker().Replace(text, m => "\\" + m.Value);
        }

        var output = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '~' or '=' or '|' or '#')
            {
                output.Append('\\');
            }

            output.Append(c);
        }

        return output.ToString();
    }

    private static string Yaml(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    // A paragraph starting with "-", "+" or "1." would become a list; "#" is already escaped inside text.
    [GeneratedRegex(@"^(?=[-+]\s)|^(?=\d+[.)]\s)", RegexOptions.Multiline)]
    private static partial Regex LineStartMarker();
}
