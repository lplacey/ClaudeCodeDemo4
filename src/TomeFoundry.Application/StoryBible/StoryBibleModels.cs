using TomeFoundry.Domain.StoryBible;

namespace TomeFoundry.Application.StoryBible;

/// <summary>One profile field (for example "Age" or "Appearance").</summary>
public sealed class StoryField
{
    public string Name { get; set; } = "";

    public string Value { get; set; } = "";
}

/// <summary>A Story Bible entry as listed in the Characters and Locations panels and the Story Bible.</summary>
public sealed record StoryElementSummary(
    Guid Id,
    Guid ProjectId,
    StoryElementType Type,
    string Name,
    string? Tagline,
    Guid? ImageMediaId,
    bool HasNotes,
    string Preview,
    bool IsStashed,
    DateTimeOffset UpdatedUtc);

/// <summary>A full profile.</summary>
public sealed record StoryElementDetails(
    Guid Id,
    Guid ProjectId,
    StoryElementType Type,
    string Name,
    string? Tagline,
    IReadOnlyList<StoryField> Fields,
    string ContentJson,
    Guid? ImageMediaId,
    bool IsStashed,
    DateTimeOffset UpdatedUtc);

/// <summary>Editable profile fields.</summary>
public sealed class StoryElementInput
{
    public string Name { get; set; } = "";

    public string? Tagline { get; set; }

    public List<StoryField> Fields { get; set; } = [];

    public static StoryElementInput From(StoryElementDetails details) => new()
    {
        Name = details.Name,
        Tagline = details.Tagline,
        Fields = details.Fields.Select(f => new StoryField { Name = f.Name, Value = f.Value }).ToList(),
    };
}

/// <summary>An element to create from a project template.</summary>
public sealed record NewStoryElement(
    StoryElementType Type,
    string Name,
    string? Tagline,
    IReadOnlyList<StoryField> Fields,
    TomeFoundry.Application.Manuscript.ContentUpdate? Notes);

public static class StoryElementTypes
{
    public static string Label(this StoryElementType type) => type.ToString();

    public static string Plural(this StoryElementType type) => type switch
    {
        StoryElementType.Character => "Characters",
        StoryElementType.Location => "Locations",
        StoryElementType.Object => "Objects",
        StoryElementType.Plot => "Plots",
        _ => "Themes",
    };

    public static string Icon(this StoryElementType type) => type switch
    {
        StoryElementType.Character => "👤",
        StoryElementType.Location => "📍",
        StoryElementType.Object => "🗝",
        StoryElementType.Plot => "🧵",
        _ => "💡",
    };

    /// <summary>What the short line under the name means for each type.</summary>
    public static string TaglineLabel(this StoryElementType type) => type switch
    {
        StoryElementType.Character => "Role",
        StoryElementType.Location => "Kind of place",
        StoryElementType.Object => "What it is",
        StoryElementType.Plot => "Kind of plot",
        _ => "In a sentence",
    };

    /// <summary>The fields a new profile starts with (catalog 5.2, 6.4). Writers can rename, remove and add fields.</summary>
    public static IReadOnlyList<string> DefaultFields(this StoryElementType type) => type switch
    {
        StoryElementType.Character => ["Full name", "Age", "Occupation", "Appearance", "Personality", "Goal", "Conflict", "Backstory"],
        StoryElementType.Location => ["Region", "Description", "Atmosphere", "History", "Significance"],
        StoryElementType.Object => ["Description", "Owner", "Origin", "Significance"],
        StoryElementType.Plot => ["Premise", "Stakes", "Turning points", "Resolution"],
        _ => ["Statement", "How it shows", "Opposing view"],
    };
}
