namespace TomeFoundry.Domain.Projects;

/// <summary>
/// A user's access to a project. An Owner row is created automatically with every project,
/// so authorization is membership-based from day one.
/// </summary>
public class ProjectMember : EntityBase
{
    public Guid ProjectId { get; set; }

    public Project? Project { get; set; }

    public Guid UserId { get; set; }

    public ProjectRole Role { get; set; }
}

public enum ProjectRole
{
    Viewer,
    Annotator,
    Editor,
    Owner,
}
