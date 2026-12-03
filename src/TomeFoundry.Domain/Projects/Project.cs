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
