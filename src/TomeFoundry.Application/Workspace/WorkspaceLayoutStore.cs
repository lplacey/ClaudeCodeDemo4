using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Domain.Workspace;

namespace TomeFoundry.Application.Workspace;

/// <summary>
/// Loads and saves a user's default workspace layout JSON. Takes the user id explicitly because it is
/// called from the singleton workspace session service (debounced saves) rather than from a request.
/// </summary>
public sealed class WorkspaceLayoutStore(IAppDbContext db)
{
    public async Task<string?> LoadAsync(Guid userId, CancellationToken cancellationToken = default) =>
        await db.WorkspaceLayouts
            .Where(l => l.OwnerId == userId && l.ProjectId == null)
            .Select(l => l.LayoutJson)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task SaveAsync(Guid userId, string layoutJson, CancellationToken cancellationToken = default)
    {
        var layout = await db.WorkspaceLayouts.FirstOrDefaultAsync(l => l.OwnerId == userId && l.ProjectId == null, cancellationToken);
        if (layout is null)
        {
            layout = new WorkspaceLayout { OwnerId = userId };
            db.WorkspaceLayouts.Add(layout);
        }

        layout.LayoutJson = layoutJson;
        await db.SaveChangesAsync(cancellationToken);
    }
}
