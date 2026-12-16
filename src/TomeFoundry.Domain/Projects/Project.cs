namespace TomeFoundry.Domain.Projects;

public class Project : EntityBase
{
    public string Title { get; set; } = "";

    public string? Genre { get; set; }

    public string? Author { get; set; }

    public string? Description { get; set; }

    public ProjectStatus Status { get; set; } = ProjectStatus.Planning;

    public bool IsFavorite { get; set; }

    public bool IsArchived { get; set; }

    public Guid? CoverMediaId { get; set; }

    /// <summary>Target length of the manuscript in words (catalog 11.4).</summary>
    public int? WordGoal { get; set; }

    /// <summary>Words to write each day (catalog 11.1).</summary>
    public int? DailyWordGoal { get; set; }

    /// <summary>Words to write in each writing session (catalog 11.6).</summary>
    public int? SessionWordGoal { get; set; }

    /// <summary>When the manuscript is due (catalog 11.13).</summary>
    public DateOnly? Deadline { get; set; }

    /// <summary>Private by default. Sharing is delivered in Phase 1.8.</summary>
    public ProjectVisibility Visibility { get; set; } = ProjectVisibility.Private;

    public List<ProjectMember> Members { get; set; } = [];
}

public enum ProjectStatus
{
    Planning,
    Drafting,
    Revising,
    Editing,
    Complete,
}

public enum ProjectVisibility
{
    Private,
    Shared,
}
