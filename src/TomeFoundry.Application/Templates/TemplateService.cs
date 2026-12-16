using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Authorization;
using TomeFoundry.Application.Formats;
using TomeFoundry.Application.Import;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Application.Projects;
using TomeFoundry.Application.StoryBible;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Templates;

namespace TomeFoundry.Application.Templates;

/// <summary>
/// Project templates (catalog 1.3, 1.4, 1.20, 4.7–4.11): built-in story structures and guided templates, plus templates
/// writers save from their own projects. A new project gets the template's structure, guidance and Story Bible entries.
/// </summary>
public sealed class TemplateService(
    IAppDbContext db,
    ICurrentUser currentUser,
    IProjectAuthorizer authorizer,
    ProjectService projects,
    ManuscriptService manuscript,
    StoryBibleService storyBible)
{
    public const string BlankKey = "blank";
    private const string CustomPrefix = "custom:";
    private const string ResourcePrefix = "TomeFoundry.Templates.";

    private static readonly Lazy<IReadOnlyList<(string Key, TemplateDefinition Definition)>> BuiltIn = new(LoadBuiltIn);

    /// <summary>The blank template first, then built-in templates by category, then the writer's own.</summary>
    public async Task<IReadOnlyList<TemplateSummary>> ListAsync(CancellationToken cancellationToken = default)
    {
        var userId = currentUser.UserId;
        var custom = await db.ProjectTemplates.AsNoTracking().Where(t => t.OwnerId == userId)
            .OrderBy(t => t.Name).ToListAsync(cancellationToken);
        var list = new List<TemplateSummary>
        {
            new(BlankKey, "Blank novel", "Chapter 1 with a first scene, a title page and an About the Author page.", "Basic", false, 1, 1, 0, ["Chapter 1", "  Scene 1"]),
        };
        list.AddRange(BuiltIn.Value.Select(t => Summarize(t.Key, t.Definition, isCustom: false)));
        foreach (var template in custom)
        {
            if (Parse(template.Json) is { } definition)
            {
                definition.Name = template.Name;
                definition.Description = template.Description;
                list.Add(Summarize(CustomPrefix + template.Id, definition, isCustom: true));
            }
        }

        return list;
    }

    /// <summary>Creates a project from a template (null or <see cref="BlankKey"/>: the default structure).</summary>
    public async Task<TemplateProject> CreateProjectAsync(ProjectInput input, string? templateKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(templateKey) || templateKey == BlankKey)
        {
            var id = await projects.CreateAsync(input, cancellationToken);
            return new TemplateProject(id, (await manuscript.GetTreeAsync(id, cancellationToken)).FirstDocument()?.Id);
        }

        var definition = await FindAsync(templateKey, cancellationToken) ?? throw new NotFoundException("The template doesn't exist.");
        var projectId = await projects.CreateAsync(input, cancellationToken, withDefaultManuscript: false);

        var imported = new ImportedManuscript();
        imported.FrontMatter.AddRange(definition.FrontMatter.Select(ToImported));
        imported.Body.AddRange(definition.Body.Select(ToImported));
        imported.BackMatter.AddRange(definition.BackMatter.Select(ToImported));
        await manuscript.AddImportedAsync(projectId, imported, cancellationToken);
        if (definition.StoryElements.Count > 0)
        {
            await storyBible.AddFromTemplateAsync(projectId, definition.StoryElements.Select(e => new NewStoryElement(
                e.Type, e.Name, e.Tagline, e.Fields,
                string.IsNullOrEmpty(e.ContentJson) ? null : new ContentUpdate(e.ContentJson, Pm.PlainText(Pm.Blocks(e.ContentJson))))), cancellationToken);
        }

        var tree = await manuscript.GetTreeAsync(projectId, cancellationToken);
        return new TemplateProject(projectId, tree.FirstDocument()?.Id);
    }

    /// <summary>
    /// Saves a project's structure as one of the writer's own templates (catalog 1.4): the tree with titles and
    /// summaries, optionally the text and the Story Bible. Stashed items aren't included.
    /// </summary>
    public async Task<string> SaveFromProjectAsync(
        Guid projectId, string name, string? description, bool includeText, bool includeStoryBible, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.View, cancellationToken);
        var cleanName = name?.Trim() ?? "";
        if (cleanName.Length == 0)
        {
            throw new AppValidationException("Give the template a name.");
        }

        var tree = await manuscript.GetTreeAsync(projectId, cancellationToken);
        var ids = tree.Nodes.Select(n => n.Id).ToList();
        var nodes = await db.ManuscriptNodes.AsNoTracking().Where(n => ids.Contains(n.Id)).ToDictionaryAsync(n => n.Id, cancellationToken);
        var contents = includeText
            ? await db.ManuscriptContents.AsNoTracking().Where(c => c.ProjectId == projectId && ids.Contains(c.NodeId) && c.ContentJson != "")
                .ToDictionaryAsync(c => c.NodeId, c => c.ContentJson, cancellationToken)
            : [];

        TemplateNode Build(NodeSummary node) => new()
        {
            Type = node.NodeType,
            Title = node.Title,
            Summary = nodes[node.Id].Summary,
            ContentJson = contents.GetValueOrDefault(node.Id),
            Children = tree.ChildrenOf(node.Id).Select(Build).ToList(),
        };

        var definition = new TemplateDefinition
        {
            Name = cleanName,
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            Category = "My templates",
            FrontMatter = tree.ChildrenOf(tree.Section(ManuscriptNodeType.FrontMatter).Id).Select(Build).ToList(),
            Body = tree.ChildrenOf(tree.Section(ManuscriptNodeType.Body).Id).Select(Build).ToList(),
            BackMatter = tree.ChildrenOf(tree.Section(ManuscriptNodeType.BackMatter).Id).Select(Build).ToList(),
        };
        if (includeStoryBible)
        {
            foreach (var summary in await storyBible.ListAsync(projectId, cancellationToken: cancellationToken))
            {
                var element = await storyBible.GetAsync(summary.Id, cancellationToken);
                definition.StoryElements.Add(new TemplateElement
                {
                    Type = element.Type,
                    Name = element.Name,
                    Tagline = element.Tagline,
                    Fields = element.Fields.ToList(),
                    ContentJson = string.IsNullOrEmpty(element.ContentJson) ? null : element.ContentJson,
                });
            }
        }

        var template = new ProjectTemplate
        {
            Id = ManuscriptService.NewId(),
            Name = cleanName.Length <= 200 ? cleanName : cleanName[..200],
            Description = definition.Description is { Length: > 1000 } d ? d[..1000] : definition.Description,
            Json = JsonSerializer.Serialize(definition, TemplateDefinition.Json),
            OwnerId = currentUser.UserId,
        };
        db.ProjectTemplates.Add(template);
        await db.SaveChangesAsync(cancellationToken);
        return CustomPrefix + template.Id;
    }

    /// <summary>Deletes one of the writer's own templates.</summary>
    public async Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        var template = await FindCustomAsync(key, cancellationToken) ?? throw new NotFoundException("The template doesn't exist.");
        db.ProjectTemplates.Remove(template);
        await db.SaveChangesAsync(cancellationToken);
    }

    // ---------------------------------------------------------------- internals

    private async Task<TemplateDefinition?> FindAsync(string key, CancellationToken cancellationToken)
    {
        if (key.StartsWith(CustomPrefix, StringComparison.Ordinal))
        {
            return await FindCustomAsync(key, cancellationToken) is { } custom ? Parse(custom.Json) : null;
        }

        return BuiltIn.Value.FirstOrDefault(t => t.Key == key).Definition;
    }

    /// <summary>Custom templates belong to the writer who saved them.</summary>
    private async Task<ProjectTemplate?> FindCustomAsync(string key, CancellationToken cancellationToken)
    {
        if (!key.StartsWith(CustomPrefix, StringComparison.Ordinal) || !Guid.TryParse(key[CustomPrefix.Length..], out var id))
        {
            return null;
        }

        var userId = currentUser.UserId;
        return await db.ProjectTemplates.FirstOrDefaultAsync(t => t.Id == id && t.OwnerId == userId, cancellationToken);
    }

    private static ImportedNode ToImported(TemplateNode node)
    {
        var imported = new ImportedNode
        {
            Type = node.Type,
            Title = node.Title,
            Summary = node.Summary,
            Blocks = string.IsNullOrEmpty(node.ContentJson) ? [] : Pm.Blocks(node.ContentJson),
        };
        imported.Children.AddRange(node.Children.Select(ToImported));
        return imported;
    }

    private static TemplateSummary Summarize(string key, TemplateDefinition definition, bool isCustom)
    {
        var all = definition.AllNodes().ToList();
        var outline = new List<string>();
        void Walk(IEnumerable<TemplateNode> nodes, int depth)
        {
            foreach (var node in nodes)
            {
                if (outline.Count < 40)
                {
                    outline.Add(new string(' ', depth * 2) + node.Title);
                }

                Walk(node.Children, depth + 1);
            }
        }

        Walk(definition.Body, 0);
        return new TemplateSummary(key, definition.Name, definition.Description, definition.Category, isCustom,
            all.Count(n => n.Type == ManuscriptNodeType.Chapter), all.Count(n => n.Type == ManuscriptNodeType.Scene),
            definition.StoryElements.Count, outline);
    }

    internal static TemplateDefinition? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<TemplateDefinition>(json, TemplateDefinition.Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The JSON files embedded from Templates/BuiltIn, ordered by category and then the order in their file names.</summary>
    internal static IReadOnlyList<(string Key, TemplateDefinition Definition)> LoadBuiltIn()
    {
        var assembly = typeof(TemplateService).Assembly;
        var list = new List<(string File, string Key, TemplateDefinition Definition)>();
        foreach (var resource in assembly.GetManifestResourceNames().Where(r => r.StartsWith(ResourcePrefix, StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            var definition = JsonSerializer.Deserialize<TemplateDefinition>(stream, TemplateDefinition.Json)
                ?? throw new InvalidOperationException($"Template {resource} is empty.");
            var file = resource[ResourcePrefix.Length..^".json".Length];
            // Files are named "NN-key.json"; the number orders them.
            var key = file.Contains('-') && char.IsDigit(file[0]) ? file[(file.IndexOf('-') + 1)..] : file;
            list.Add((file, key, definition));
        }

        return list.OrderBy(t => t.File, StringComparer.Ordinal).Select(t => (t.Key, t.Definition)).ToList();
    }
}
