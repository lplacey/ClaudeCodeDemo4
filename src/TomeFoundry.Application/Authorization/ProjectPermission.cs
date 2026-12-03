using TomeFoundry.Domain.Projects;

namespace TomeFoundry.Application.Authorization;

public enum ProjectPermission
{
    View,
    Annotate,
    Edit,
    Manage,
}

public static class ProjectPermissions
{
    /// <summary>
    /// Role matrix: Owner = everything; Editor (Full edit) = view, annotate, edit; Annotator = view, annotate; Viewer = view.
    /// A Private project grants access to its Owner only; other memberships are suspended, not deleted.
    /// </summary>
    public static bool Allows(ProjectRole role, ProjectVisibility visibility, ProjectPermission permission)
    {
        if (role == ProjectRole.Owner)
        {
            return true;
        }

        if (visibility == ProjectVisibility.Private)
        {
            return false;
        }

        return permission switch
        {
            ProjectPermission.View => true,
            ProjectPermission.Annotate => role is ProjectRole.Annotator or ProjectRole.Editor,
            ProjectPermission.Edit => role == ProjectRole.Editor,
            _ => false,
        };
    }
}
