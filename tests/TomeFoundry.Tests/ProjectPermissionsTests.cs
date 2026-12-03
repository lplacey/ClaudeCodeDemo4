using TomeFoundry.Application.Authorization;
using TomeFoundry.Domain.Projects;

namespace TomeFoundry.Tests;

public sealed class ProjectPermissionsTests
{
    [Theory]
    // role, visibility, view, annotate, edit, manage
    [InlineData(ProjectRole.Owner, ProjectVisibility.Private, true, true, true, true)]
    [InlineData(ProjectRole.Owner, ProjectVisibility.Shared, true, true, true, true)]
    [InlineData(ProjectRole.Editor, ProjectVisibility.Shared, true, true, true, false)]
    [InlineData(ProjectRole.Annotator, ProjectVisibility.Shared, true, true, false, false)]
    [InlineData(ProjectRole.Viewer, ProjectVisibility.Shared, true, false, false, false)]
    [InlineData(ProjectRole.Editor, ProjectVisibility.Private, false, false, false, false)]
    [InlineData(ProjectRole.Viewer, ProjectVisibility.Private, false, false, false, false)]
    public void RoleMatrix(ProjectRole role, ProjectVisibility visibility, bool view, bool annotate, bool edit, bool manage)
    {
        Assert.Equal(view, ProjectPermissions.Allows(role, visibility, ProjectPermission.View));
        Assert.Equal(annotate, ProjectPermissions.Allows(role, visibility, ProjectPermission.Annotate));
        Assert.Equal(edit, ProjectPermissions.Allows(role, visibility, ProjectPermission.Edit));
        Assert.Equal(manage, ProjectPermissions.Allows(role, visibility, ProjectPermission.Manage));
    }
}
