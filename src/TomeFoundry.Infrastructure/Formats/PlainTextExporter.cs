using System.Text;
using TomeFoundry.Application.Export;
using TomeFoundry.Application.Formats;

namespace TomeFoundry.Infrastructure.Formats;

/// <summary>Plain-text export (catalog 13.7): paragraphs separated by blank lines, "* * *" scene breaks, UTF-8.</summary>
public sealed class PlainTextExporter : IManuscriptExporter
{
    public ExportFormat Format => ExportFormat.PlainText;

    public string Extension => ".txt";

    public string ContentType => "text/plain; charset=utf-8";

    public byte[] Write(CompiledManuscript manuscript)
    {
        var paragraphs = new List<string>();
        foreach (var item in manuscript.Items)
        {
            switch (item.Kind)
            {
                case CompiledKind.TitlePage:
                    paragraphs.Add(manuscript.Title);
                    if (!string.IsNullOrWhiteSpace(manuscript.Author))
                    {
                        paragraphs.Add($"by {manuscript.Author}");
                    }

                    break;
                case CompiledKind.Heading:
                    paragraphs.Add(item.Level <= 2 ? $"\n{item.Title}" : item.Title ?? "");
                    break;
                case CompiledKind.SceneBreak:
                    paragraphs.Add(ExportText.SceneBreak);
                    break;
                case CompiledKind.Text:
                    foreach (var block in item.Blocks ?? [])
                    {
                        Block(block, paragraphs, "");
                    }

                    break;
            }
        }

        var text = string.Join("\n\n", paragraphs.Where(p => p.Length > 0)).TrimStart('\n') + "\n";
        return Encoding.UTF8.GetBytes(text.ReplaceLineEndings(Environment.NewLine == "\r\n" ? "\r\n" : "\n"));
    }

    private static void Block(PmNode block, List<string> output, string indent)
    {
        switch (block.Type)
        {
            case "paragraph" or "heading":
                var text = block.InnerText();
                if (text.Trim().Length > 0)
                {
                    output.Add(indent + text.Replace("\n", "\n" + indent));
                }

                break;
            case "blockquote":
                foreach (var child in block.Children)
                {
                    Block(child, output, indent + "    ");
                }

                break;
            case "bulletList" or "orderedList":
                var number = block.IntAttr("start", 1);
                foreach (var item in block.Children)
                {
                    var marker = block.Type == "bulletList" ? "- " : $"{number++}. ";
                    var lines = new List<string>();
                    foreach (var child in item.Children)
                    {
                        Block(child, lines, "");
                    }

                    output.Add(indent + marker + string.Join("\n" + indent + new string(' ', marker.Length), lines));
                }

                break;
            case "horizontalRule":
                output.Add(indent + ExportText.SceneBreak);
                break;
            default:
                foreach (var child in block.Children)
                {
                    Block(child, output, indent);
                }

                break;
        }
    }
}
