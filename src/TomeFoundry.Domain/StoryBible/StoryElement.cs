namespace TomeFoundry.Domain.StoryBible;

/// <summary>
/// One entry in a project's Story Bible (catalog 5.1, 5.2, 6.1, 6.3, 6.4): a character, location, object, plot or theme.
/// Profiles have free-form fields (<see cref="FieldsJson"/>), rich-text notes and an optional picture (5.5, 6.5).
/// </summary>
public class StoryElement : EntityBase
{
    public Guid ProjectId { get; set; }

    public StoryElementType Type { get; set; }

    public string Name { get; set; } = "";

    /// <summary>A short line shown under the name in lists: a character's role, a location's kind, and so on.</summary>
    public string? Tagline { get; set; }

    /// <summary>The profile's fields as a JSON array of { "name", "value" } pairs, in display order.</summary>
    public string FieldsJson { get; set; } = "[]";

    /// <summary>The editor's ProseMirror document for the element's notes (empty when there are none).</summary>
    public string ContentJson { get; set; } = "";

    public string PlainText { get; set; } = "";

    public Guid? ImageMediaId { get; set; }

    /// <summary>Kept out of the Story Bible lists but not deleted (catalog 4.26, alternative plots; the Stash).</summary>
    public bool IsStashed { get; set; }

    public int SortOrder { get; set; }
}

public enum StoryElementType
{
    Character,
    Location,
    Object,
    Plot,
    Theme,
}
