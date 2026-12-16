namespace TomeFoundry.Domain.Manuscript;

/// <summary>
/// One item in a project's manuscript tree (the "binder"): a section container, part, chapter, scene, folder or
/// front/back-matter page. Every non-container node can hold its own text (<see cref="ManuscriptContent"/>).
/// </summary>
public class ManuscriptNode : EntityBase
{
    public Guid ProjectId { get; set; }

    /// <summary>Null only for the three section containers (front matter, manuscript, back matter).</summary>
    public Guid? ParentId { get; set; }

    public ManuscriptNodeType NodeType { get; set; }

    public string Title { get; set; } = "";

    /// <summary>Position among siblings, kept dense (0, 1, 2…).</summary>
    public int SortOrder { get; set; }

    public NodeStatus Status { get; set; } = NodeStatus.None;

    public string? Summary { get; set; }

    public bool IsFavorite { get; set; }

    /// <summary>Words in this node's own text (not including children); recalculated on every save.</summary>
    public int WordCount { get; set; }

    public int CharacterCount { get; set; }

    /// <summary>
    /// Set aside in the Stash (catalog 3.11): hidden from the manuscript, its counts and exports, with everything
    /// beneath it, but kept so it can be put back.
    /// </summary>
    public bool IsStashed { get; set; }
}

public enum ManuscriptNodeType
{
    FrontMatter,
    Body,
    BackMatter,
    Part,
    Chapter,
    Scene,
    Folder,
    Page,
}

/// <summary>Progress status for chapters and scenes (catalog 3.12, 3.13).</summary>
public enum NodeStatus
{
    None,
    Planned,
    Drafted,
    Revised,
    Complete,
}

public static class ManuscriptNodeTypes
{
    public static bool IsContainer(this ManuscriptNodeType type) =>
        type is ManuscriptNodeType.FrontMatter or ManuscriptNodeType.Body or ManuscriptNodeType.BackMatter;

    /// <summary>Scenes and pages are leaves; everything else can hold children.</summary>
    public static bool IsLeaf(this ManuscriptNodeType type) =>
        type is ManuscriptNodeType.Scene or ManuscriptNodeType.Page;
}
