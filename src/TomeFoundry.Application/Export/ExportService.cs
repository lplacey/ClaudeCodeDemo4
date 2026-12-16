using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Authorization;
using TomeFoundry.Application.Formats;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Domain.Manuscript;

namespace TomeFoundry.Application.Export;

/// <summary>Compiles a manuscript (catalog 13.1) and exports it as DOCX, PDF, Markdown, plain text or RTF (1.16, 16.14).</summary>
public sealed class ExportService(IAppDbContext db, IProjectAuthorizer authorizer, ManuscriptService manuscript, IEnumerable<IManuscriptExporter> exporters)
{
    public async Task<ExportFile> ExportAsync(Guid projectId, ExportOptions options, CancellationToken cancellationToken = default)
    {
        var exporter = exporters.FirstOrDefault(e => e.Format == options.Format)
            ?? throw new AppValidationException($"Export to {options.Format} isn't available.");
        var compiled = await CompileAsync(projectId, options, cancellationToken);
        if (compiled.Items.Count == 0)
        {
            throw new AppValidationException("There's nothing to export yet.");
        }

        var title = compiled.Title;
        if (options.RootNodeId is { } root && compiled.Items.FirstOrDefault(i => i.Kind == CompiledKind.Heading) is { Title: { } part })
        {
            title = $"{title} - {part}";
        }

        return new ExportFile(exporter.Write(compiled), $"{SafeFileName(title)}{exporter.Extension}", exporter.ContentType);
    }

    /// <summary>The manuscript in reading order with headings, scene breaks and text, as every exporter sees it.</summary>
    public async Task<CompiledManuscript> CompileAsync(Guid projectId, ExportOptions options, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.View, cancellationToken);
        var project = await db.Projects.AsNoTracking().Where(p => p.Id == projectId)
            .Select(p => new { p.Title, p.Author }).FirstAsync(cancellationToken);
        var tree = await manuscript.GetTreeAsync(projectId, cancellationToken);
        var contents = await db.ManuscriptContents.AsNoTracking()
            .Where(c => c.ProjectId == projectId)
            .ToDictionaryAsync(c => c.NodeId, c => c.ContentJson, cancellationToken);

        var compiled = new CompiledManuscript { Title = project.Title, Author = project.Author };
        var compiler = new Compiler(compiled, tree, options, id => Pm.Blocks(contents.GetValueOrDefault(id)));
        if (options.RootNodeId is { } root)
        {
            var node = tree.Find(root) ?? throw new NotFoundException("The manuscript item doesn't exist.");
            compiler.Visit(node, SectionOf(tree, node));
        }
        else
        {
            if (options.IncludeFrontMatter)
            {
                compiler.Visit(tree.Section(ManuscriptNodeType.FrontMatter), ManuscriptNodeType.FrontMatter);
            }

            compiler.Visit(tree.Section(ManuscriptNodeType.Body), ManuscriptNodeType.Body);
            if (options.IncludeBackMatter)
            {
                compiler.Visit(tree.Section(ManuscriptNodeType.BackMatter), ManuscriptNodeType.BackMatter);
            }
        }

        return compiled;
    }

    private static ManuscriptNodeType SectionOf(ManuscriptTree tree, NodeSummary node)
    {
        var current = node;
        while (current.ParentId is { } parent && tree.Find(parent) is { } p)
        {
            current = p;
        }

        return current.NodeType;
    }

    internal static string SafeFileName(string title)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var name = new string(title.Select(c => invalid.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray()).Trim().TrimEnd('.');
        name = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return name.Length == 0 ? "Manuscript" : name.Length > 120 ? name[..120] : name;
    }

    private sealed class Compiler(CompiledManuscript output, ManuscriptTree tree, ExportOptions options, Func<Guid, List<PmNode>> blocksOf)
    {
        // True once any text has been written since the last heading, so the next scene needs a break before it.
        private bool textSinceHeading;

        public void Visit(NodeSummary node, ManuscriptNodeType section)
        {
            var blocks = node.NodeType.IsContainer() ? [] : blocksOf(node.Id);
            var children = tree.ChildrenOf(node.Id).ToList();
            switch (node.NodeType)
            {
                case ManuscriptNodeType.FrontMatter or ManuscriptNodeType.Body or ManuscriptNodeType.BackMatter:
                    break;
                case ManuscriptNodeType.Page or ManuscriptNodeType.Folder when section != ManuscriptNodeType.Body:
                    if (node.NodeType == ManuscriptNodeType.Page && node.Title.Equals("Title Page", StringComparison.OrdinalIgnoreCase))
                    {
                        Add(Pm.IsEmpty(blocks)
                            ? new CompiledItem(CompiledKind.TitlePage, Title: output.Title)
                            : new CompiledItem(CompiledKind.Text, Blocks: blocks, PageBreakBefore: true));
                        blocks = [];
                    }
                    else if (!Pm.IsEmpty(blocks))
                    {
                        Heading(2, node.Title, pageBreak: true);
                    }

                    break;
                case ManuscriptNodeType.Part:
                    Heading(1, node.Title, options.ChapterPageBreaks);
                    break;
                case ManuscriptNodeType.Chapter:
                    Heading(2, node.Title, options.ChapterPageBreaks);
                    break;
                case ManuscriptNodeType.Scene:
                    if (options.SceneTitles)
                    {
                        Heading(3, node.Title, pageBreak: false);
                    }
                    else if (textSinceHeading && !Pm.IsEmpty(blocks))
                    {
                        Add(new CompiledItem(CompiledKind.SceneBreak));
                    }

                    break;
            }

            if (!Pm.IsEmpty(blocks))
            {
                Add(new CompiledItem(CompiledKind.Text, Blocks: blocks));
                textSinceHeading = true;
            }

            foreach (var child in children)
            {
                Visit(child, section);
            }
        }

        private void Heading(int level, string title, bool pageBreak)
        {
            Add(new CompiledItem(CompiledKind.Heading, level, title, PageBreakBefore: pageBreak));
            textSinceHeading = false;
        }

        private void Add(CompiledItem item) =>
            // Nothing comes before the first item, so it never needs a page break.
            output.Items.Add(output.Items.Count == 0 && item.PageBreakBefore ? item with { PageBreakBefore = false } : item);
    }
}
