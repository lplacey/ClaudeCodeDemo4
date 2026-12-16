using System.Text.RegularExpressions;
using TomeFoundry.Application.Formats;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Domain.Manuscript;

namespace TomeFoundry.Application.Import;

/// <summary>
/// Turns a flat run of blocks (a Word, Markdown or plain-text file) into parts, chapters and scenes, using its
/// headings and scene-break lines.
/// </summary>
public static partial class ImportStructure
{
    /// <summary>
    /// Builds the manuscript. Heading levels are mapped by how many are used: one level gives chapters; two give
    /// chapters and scenes (or parts and chapters when the top headings read "Part …" or "Book …"); three give parts,
    /// chapters and scenes. A lone top-level heading at the very start, followed by deeper headings, is the book title.
    /// </summary>
    /// <param name="levelRoles">Fixed heading roles (used by plain text, whose "Part"/"Chapter" lines are already classified).</param>
    public static void Build(
        ImportedManuscript target, List<PmNode> blocks, ImportOptions options, string fallbackTitle,
        IReadOnlyDictionary<int, ManuscriptNodeType>? levelRoles = null)
    {
        blocks = blocks.ToList();
        var roles = new Dictionary<int, ManuscriptNodeType>();
        if (options.SplitAtHeadings)
        {
            if (levelRoles is null)
            {
                ExtractTitle(target, blocks);
                roles = InferRoles(blocks);
            }
            else
            {
                roles = new Dictionary<int, ManuscriptNodeType>(levelRoles);
            }
        }

        var deepestRole = roles.Count == 0 ? 0 : roles.Keys.Max();
        var preamble = new List<PmNode>();
        ImportedNode? part = null, chapter = null, scene = null;
        var counts = new Dictionary<ManuscriptNodeType, int>();

        foreach (var block in blocks)
        {
            if (block.Type == "heading" && roles.TryGetValue(block.IntAttr("level", 1), out var role))
            {
                var title = Clean(block.InnerText());
                counts[role] = counts.GetValueOrDefault(role) + 1;
                var node = new ImportedNode
                {
                    Type = role,
                    Title = title.Length > 0 ? title : $"{role} {counts[role]}",
                };
                switch (role)
                {
                    case ManuscriptNodeType.Part:
                        target.Body.Add(node);
                        part = node;
                        chapter = null;
                        scene = null;
                        break;
                    case ManuscriptNodeType.Chapter:
                        (part?.Children ?? target.Body).Add(node);
                        chapter = node;
                        scene = null;
                        break;
                    default:
                        (chapter?.Children ?? part?.Children ?? target.Body).Add(node);
                        scene = node;
                        break;
                }

                continue;
            }

            var content = block.Type == "heading" ? Relevel(block, deepestRole) : block;
            var holder = scene ?? chapter ?? part;
            if (holder is null)
            {
                preamble.Add(content);
            }
            else
            {
                holder.Blocks.Add(content);
            }
        }

        if (target.Body.Count == 0)
        {
            // No headings: the whole file is one chapter.
            target.Body.Add(new ImportedNode { Type = ManuscriptNodeType.Chapter, Title = Clean(fallbackTitle) is { Length: > 0 } t ? t : "Chapter 1", Blocks = preamble });
        }
        else if (!Pm.IsEmpty(preamble))
        {
            // Text before the first heading (title page, dedication…) becomes a front-matter page.
            target.FrontMatter.Add(new ImportedNode { Type = ManuscriptNodeType.Page, Title = "Opening Pages", Blocks = preamble });
        }

        if (options.SplitAtSceneBreaks)
        {
            foreach (var node in target.Body.SelectMany(n => n.SelfAndDescendants()).ToList())
            {
                SplitAtSceneBreaks(node);
            }
        }

        foreach (var node in target.AllNodes())
        {
            node.Blocks = Trim(node.Blocks);
        }
    }

    /// <summary>
    /// Changes types that the structure rules don't allow where they are (for example a chapter inside a chapter, or a
    /// scene with children), so any imported tree can be saved. See <see cref="ManuscriptRules"/>.
    /// </summary>
    public static void Normalize(IEnumerable<ImportedNode> nodes, ManuscriptNodeType section)
    {
        foreach (var node in nodes)
        {
            Normalize(node, [section]);
        }
    }

    private static void Normalize(ImportedNode node, List<ManuscriptNodeType> ancestors)
    {
        var inBody = ancestors[^1] == ManuscriptNodeType.Body;
        var hasChildren = node.Children.Count > 0;
        var underChapter = ancestors.Contains(ManuscriptNodeType.Chapter);
        var underPart = ancestors.Contains(ManuscriptNodeType.Part);
        node.Type = (node.Type, inBody) switch
        {
            (_, false) when node.Type.IsContainer() => ManuscriptNodeType.Folder,
            (ManuscriptNodeType.Folder, _) => ManuscriptNodeType.Folder,
            (_, false) => hasChildren ? ManuscriptNodeType.Folder : ManuscriptNodeType.Page,
            (ManuscriptNodeType.Part, true) when underPart || underChapter => underChapter ? ManuscriptNodeType.Folder : ManuscriptNodeType.Chapter,
            (ManuscriptNodeType.Chapter, true) when underChapter => hasChildren ? ManuscriptNodeType.Folder : ManuscriptNodeType.Scene,
            (ManuscriptNodeType.Scene or ManuscriptNodeType.Page, true) when hasChildren => underChapter ? ManuscriptNodeType.Folder : ManuscriptNodeType.Chapter,
            (ManuscriptNodeType.Page, true) => ManuscriptNodeType.Scene,
            (_, true) when node.Type.IsContainer() => ManuscriptNodeType.Folder,
            _ => node.Type,
        };

        var childAncestors = new List<ManuscriptNodeType>(ancestors.Count + 1) { node.Type };
        childAncestors.AddRange(ancestors);
        foreach (var child in node.Children)
        {
            Normalize(child, childAncestors);
        }
    }

    /// <summary>Lines such as "* * *", "***", "#", "~~~" or a horizontal rule.</summary>
    public static bool IsSceneBreak(PmNode block) =>
        block.Type == "horizontalRule" || (block.Type == "paragraph" && SceneBreakPattern().IsMatch(block.InnerText()));

    private static void SplitAtSceneBreaks(ImportedNode node)
    {
        if (node.Children.Count > 0 || !node.Blocks.Any(IsSceneBreak))
        {
            return;
        }

        var segments = new List<List<PmNode>> { new() };
        foreach (var block in node.Blocks)
        {
            if (IsSceneBreak(block))
            {
                segments.Add([]);
            }
            else
            {
                segments[^1].Add(block);
            }
        }

        segments = segments.Where(s => !Pm.IsEmpty(s)).ToList();
        if (node.Type == ManuscriptNodeType.Chapter && segments.Count >= 2)
        {
            node.Blocks = [];
            for (var i = 0; i < segments.Count; i++)
            {
                node.Children.Add(new ImportedNode { Type = ManuscriptNodeType.Scene, Title = $"Scene {i + 1}", Blocks = segments[i] });
            }
        }
        else
        {
            // A scene or part keeps its text; only the break markers go.
            node.Blocks = segments.SelectMany(s => s).ToList();
        }
    }

    /// <summary>
    /// A lone top-level heading at the very start is the book title, unless the file already named its title or the
    /// heading reads like a chapter or part ("Chapter One", "One", "Part I", "Prologue").
    /// </summary>
    private static void ExtractTitle(ImportedManuscript target, List<PmNode> blocks)
    {
        var first = blocks.FindIndex(b => !Pm.IsEmpty([b]));
        if (target.Title is not null || first < 0 || blocks[first] is not { Type: "heading" } heading || heading.IntAttr("level", 1) != 1)
        {
            return;
        }

        var text = Clean(heading.InnerText());
        var headings = blocks.Where(b => b.Type == "heading").ToList();
        if (headings.Count(h => h.IntAttr("level", 1) == 1) == 1 && headings.Any(h => h.IntAttr("level", 1) > 1)
            && !PartPattern().IsMatch(text) && !ChapterPattern().IsMatch(text))
        {
            target.Title = text;
            blocks.RemoveAt(first);
        }
    }

    private static Dictionary<int, ManuscriptNodeType> InferRoles(List<PmNode> blocks)
    {
        var headings = blocks.Where(b => b.Type == "heading").ToList();
        var levels = headings.Select(h => h.IntAttr("level", 1)).Distinct().Order().ToList();
        var roles = new Dictionary<int, ManuscriptNodeType>();
        switch (levels.Count)
        {
            case 0:
                break;
            case 1:
                roles[levels[0]] = ManuscriptNodeType.Chapter;
                break;
            case 2:
                var tops = headings.Where(h => h.IntAttr("level", 1) == levels[0]).ToList();
                var areParts = tops.All(h => PartPattern().IsMatch(h.InnerText()));
                roles[levels[0]] = areParts ? ManuscriptNodeType.Part : ManuscriptNodeType.Chapter;
                roles[levels[1]] = areParts ? ManuscriptNodeType.Chapter : ManuscriptNodeType.Scene;
                break;
            default:
                roles[levels[0]] = ManuscriptNodeType.Part;
                roles[levels[1]] = ManuscriptNodeType.Chapter;
                roles[levels[2]] = ManuscriptNodeType.Scene;
                break;
        }

        return roles;
    }

    /// <summary>Headings below the structural levels stay in the text as the editor's heading 1–3.</summary>
    private static PmNode Relevel(PmNode heading, int deepestRole)
    {
        var level = heading.IntAttr("level", 1);
        var newLevel = Math.Clamp(level > deepestRole ? level - deepestRole : level, 1, 3);
        var attrs = new Dictionary<string, object?>(heading.Attrs ?? []) { ["level"] = newLevel };
        return new PmNode { Type = "heading", Attrs = attrs, Content = heading.Content };
    }

    private static List<PmNode> Trim(List<PmNode> blocks)
    {
        var start = 0;
        var end = blocks.Count;
        while (start < end && IsBlank(blocks[start]))
        {
            start++;
        }

        while (end > start && IsBlank(blocks[end - 1]))
        {
            end--;
        }

        return blocks.GetRange(start, end - start);
    }

    private static bool IsBlank(PmNode block) => block.Type == "paragraph" && string.IsNullOrWhiteSpace(block.InnerText());

    private static string Clean(string title)
    {
        var text = WhitespacePattern().Replace(title, " ").Trim();
        return text.Length <= 200 ? text : text[..200];
    }

    [GeneratedRegex(@"^\s*(?:(?:[*•·]\s*){3,}|#|(?:~\s*){3,}|(?:-\s*){3,}|(?:_\s*){3,}|§)\s*$")]
    private static partial Regex SceneBreakPattern();

    [GeneratedRegex(@"^\s*(part|book|volume)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PartPattern();

    [GeneratedRegex(@"^\s*(chapter|prologue|epilogue|interlude|\d+\b|[ivxlc]+\b|one|two|three|four|five|six|seven|eight|nine|ten)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespacePattern();
}
