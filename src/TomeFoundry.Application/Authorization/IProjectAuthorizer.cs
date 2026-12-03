using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Domain.Projects;

namespace TomeFoundry.Application.Authorization;

/// <summary>Every service operation on a project goes through this check, so the UI is never the only gate.</summary>
public interface IProjectAuthorizer
{
    Task<bool> HasPermissionAsync(Guid projectId, ProjectPermission permission, CancellationToken cancellationToken = default);

    /// <summary>
    /// Throws <see cref="NotFoundException"/> when the project isn't visible to the user,
    /// or <see cref="ForbiddenException"/> when the user's role is insufficient.
    /// </summary>
    Task EnsureAsync(Guid projectId, ProjectPermission permission, CancellationToken cancellationToken = default);
}

public sealed class ProjectAuthorizer(IAppDbContext db, ICurrentUser currentUser) : IProjectAuthorizer
{
    public async Task<bool> HasPermissionAsync(Guid projectId, ProjectPermission permission, CancellationToken cancellationToken = default)
    {
        var access = await GetAccessAsync(projectId, cancellationToken);
        return access is { } a && ProjectPermissions.Allows(a.Role, a.Visibility, permission);
    }

    public async Task EnsureAsync(Guid projectId, ProjectPermission permission, CancellationToken cancellationToken = default)
    {
        var access = await GetAccessAsync(projectId, cancellationToken);
        if (access is not { } a || !ProjectPermissions.Allows(a.Role, a.Visibility, ProjectPermission.View))
        {
            throw new NotFoundException("Project not found.");
        }

        if (!ProjectPermissions.Allows(a.Role, a.Visibility, permission))
        {
            throw new ForbiddenException($"You don't have {permission} rights on this project.");
        }
    }

    private async Task<(ProjectRole Role, ProjectVisibility Visibility)?> GetAccessAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;
        var row = await db.ProjectMembers
            .Where(m => m.ProjectId == projectId && m.UserId == userId)
            .Select(m => new { m.Role, m.Project!.Visibility })
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : (row.Role, row.Visibility);
    }
}
