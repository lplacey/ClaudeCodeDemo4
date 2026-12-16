using System.Text.Json;
using System.Text.Json.Serialization;
using TomeFoundry.Application.StoryBible;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.StoryBible;

namespace TomeFoundry.Application.Templates;

/// <summary>
/// A project template: a manuscript structure with guidance in each item's summary, and optional Story Bible entries.
/// Built-in templates are JSON files in Templates/BuiltIn; a writer's own templates (catalog 1.4) use the same format.
/// </summary>
public sealed class TemplateDefinition
{
    public string Name { get; set; } = "";

    public string? Description { get; set; }

    /// <summary>Groups templates in the chooser, e.g. "Story structure" or "Guided".</summary>
    public string Category { get; set; } = "Custom";

    public List<TemplateNode> FrontMatter { get; set; } = [];

    public List<TemplateNode> Body { get; set; } = [];

    public List<TemplateNode> BackMatter { get; set; } = [];

    public List<TemplateElement> StoryElements { get; set; } = [];

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public IEnumerable<TemplateNode> AllNodes() => FrontMatter.Concat(Body).Concat(BackMatter).SelectMany(n => n.SelfAndDescendants());
}

public sealed class TemplateNode
{
    public ManuscriptNodeType Type { get; set; }

    public string Title { get; set; } = "";

    /// <summary>The beat's purpose or the writing prompt, shown in Scene Details, the outline and the corkboard.</summary>
    public string? Summary { get; set; }

    /// <summary>Starting text as an editor document (custom templates saved with their text).</summary>
    public string? ContentJson { get; set; }

    public List<TemplateNode> Children { get; set; } = [];

    public IEnumerable<TemplateNode> SelfAndDescendants() => Children.SelectMany(c => c.SelfAndDescendants()).Prepend(this);
}

public sealed class TemplateElement
{
    public StoryElementType Type { get; set; }

    public string Name { get; set; } = "";

    public string? Tagline { get; set; }

    public List<StoryField> Fields { get; set; } = [];

    public string? ContentJson { get; set; }
}

/// <summary>A template as listed in the new-project form.</summary>
/// <param name="Key">"blank", a built-in template's file name, or "custom:{id}".</param>
public sealed record TemplateSummary(
    string Key,
    string Name,
    string? Description,
    string Category,
    bool IsCustom,
    int Chapters,
    int Scenes,
    int StoryElements,
    IReadOnlyList<string> Outline);

public sealed record TemplateProject(Guid ProjectId, Guid? FirstDocumentId);
