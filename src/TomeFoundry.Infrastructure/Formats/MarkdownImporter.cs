using Markdig;
using Markdig.Extensions.Yaml;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using TomeFoundry.Application.Formats;
using TomeFoundry.Application.Import;

namespace TomeFoundry.Infrastructure.Formats;

/// <summary>
/// Markdown import (catalog 16.10), CommonMark plus ~~strike~~ and ==highlight==. A YAML front-matter block can give
/// the title and author (the Markdown export writes one).
/// </summary>
public sealed class MarkdownImporter : IManuscriptImporter
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseEmphasisExtras(Markdig.Extensions.EmphasisExtras.EmphasisExtraOptions.Strikethrough | Markdig.Extensions.EmphasisExtras.EmphasisExtraOptions.Marked)
        .UseYamlFrontMatter()
        .Build();

    public string Name => "Markdown file";

    public IReadOnlyList<string> Extensions { get; } = [".md", ".markdown", ".mdown", ".mkd"];

    public async Task<ImportedManuscript> ReadAsync(Stream content, string fileName, ImportOptions options, CancellationToken cancellationToken = default)
    {
        var text = await TextFiles.ReadTextAsync(content, cancellationToken);
        var imported = new ImportedManuscript();
        var document = Markdown.Parse(text, Pipeline);
        var blocks = new List<PmNode>();
        foreach (var block in document)
        {
            if (block is YamlFrontMatterBlock yaml)
            {
                ReadFrontMatter(yaml, imported);
            }
            else
            {
                Convert(block, blocks);
            }
        }

        ImportStructure.Build(imported, blocks, options, Path.GetFileNameWithoutExtension(fileName));
        return imported;
    }

    private static void ReadFrontMatter(YamlFrontMatterBlock yaml, ImportedManuscript imported)
    {
        foreach (var line in yaml.Lines.Lines.Take(yaml.Lines.Count))
        {
            var text = line.ToString();
            var colon = text.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            var key = text[..colon].Trim().ToLowerInvariant();
            var value = text[(colon + 1)..].Trim().Trim('"', '\'');
            if (value.Length == 0)
            {
                continue;
            }

            if (key == "title")
            {
                imported.Title = value;
            }
            else if (key is "author" or "authors")
            {
                imported.Author = value;
            }
        }
    }

    private static void Convert(Block block, List<PmNode> output)
    {
        switch (block)
        {
            case HeadingBlock heading:
                output.Add(Pm.Heading(heading.Level, Inlines(heading.Inline)));
                break;
            case ParagraphBlock paragraph:
                output.Add(Pm.Paragraph(Inlines(paragraph.Inline)));
                break;
            case QuoteBlock quote:
                var quoted = new List<PmNode>();
                foreach (var child in quote)
                {
                    Convert(child, quoted);
                }

                output.Add(Pm.Blockquote(quoted));
                break;
            case ListBlock list:
                var items = new List<PmNode>();
                foreach (var item in list.OfType<ListItemBlock>())
                {
                    var content = new List<PmNode>();
                    foreach (var child in item)
                    {
                        Convert(child, content);
                    }

                    items.Add(Pm.ListItem(content));
                }

                output.Add(list.IsOrdered
                    ? Pm.OrderedList(items, int.TryParse(list.OrderedStart, out var start) ? start : 1)
                    : Pm.BulletList(items));
                break;
            case ThematicBreakBlock:
                output.Add(Pm.HorizontalRule());
                break;
            case CodeBlock code:
                foreach (var line in code.Lines.Lines.Take(code.Lines.Count))
                {
                    output.Add(Pm.Paragraph(line.ToString()));
                }

                break;
            case ContainerBlock container:
                foreach (var child in container)
                {
                    Convert(child, output);
                }

                break;
        }
    }

    private static List<PmNode> Inlines(ContainerInline? container)
    {
        var builder = new PmInlineBuilder();
        if (container is not null)
        {
            Walk(container, builder, []);
        }

        return builder.Take();
    }

    private static void Walk(ContainerInline container, PmInlineBuilder builder, IReadOnlyList<string> marks)
    {
        foreach (var inline in container)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    builder.Add(literal.Content.ToString(), marks);
                    break;
                case EmphasisInline emphasis:
                    Walk(emphasis, builder, marks.Append(MarkFor(emphasis)).ToList());
                    break;
                case LineBreakInline lineBreak:
                    if (lineBreak.IsHard)
                    {
                        builder.AddBreak();
                    }
                    else
                    {
                        builder.Add(" ", marks);
                    }

                    break;
                case CodeInline code:
                    builder.Add(code.Content, marks);
                    break;
                case LinkInline { IsImage: true }:
                    break;
                case AutolinkInline autolink:
                    builder.Add(autolink.Url, marks);
                    break;
                case HtmlEntityInline entity:
                    builder.Add(entity.Transcoded.ToString(), marks);
                    break;
                case ContainerInline inner:
                    Walk(inner, builder, marks);
                    break;
            }
        }
    }

    private static string MarkFor(EmphasisInline emphasis) => emphasis.DelimiterChar switch
    {
        '~' => Pm.Strike,
        '=' => Pm.Highlight,
        _ => emphasis.DelimiterCount >= 2 ? Pm.Bold : Pm.Italic,
    };
}
