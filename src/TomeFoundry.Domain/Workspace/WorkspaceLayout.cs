namespace TomeFoundry.Domain.Workspace;

/// <summary>A user's saved workspace layout (sidebar states, panel placement, detached windows) as JSON.</summary>
public class WorkspaceLayout : EntityBase
{
    /// <summary>Null for the user's default layout.</summary>
    public Guid? ProjectId { get; set; }

    public string LayoutJson { get; set; } = "{}";
}
