using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using TomeFoundry.Domain.Comments;
using TomeFoundry.Domain.Goals;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Media;
using TomeFoundry.Domain.Preferences;
using TomeFoundry.Domain.Projects;
using TomeFoundry.Domain.Research;
using TomeFoundry.Domain.StoryBible;
using TomeFoundry.Domain.Styles;
using TomeFoundry.Domain.Templates;
using TomeFoundry.Domain.Versioning;
using TomeFoundry.Domain.Workspace;

namespace TomeFoundry.Application.Abstractions;

public interface IAppDbContext
{
    DbSet<Project> Projects { get; }

    DbSet<ProjectMember> ProjectMembers { get; }

    DbSet<MediaAsset> MediaAssets { get; }

    DbSet<WorkspaceLayout> WorkspaceLayouts { get; }

    DbSet<ManuscriptNode> ManuscriptNodes { get; }

    DbSet<ManuscriptContent> ManuscriptContents { get; }

    DbSet<ProjectStyle> ProjectStyles { get; }

    DbSet<UserPreferences> UserPreferences { get; }

    DbSet<ResearchItem> ResearchItems { get; }

    DbSet<ResearchLink> ResearchLinks { get; }

    DbSet<StoryElement> StoryElements { get; }

    DbSet<Comment> Comments { get; }

    DbSet<Snapshot> Snapshots { get; }

    DbSet<WritingSession> WritingSessions { get; }

    DbSet<WritingTask> WritingTasks { get; }

    DbSet<ProjectTemplate> ProjectTemplates { get; }

    EntityEntry<TEntity> Entry<TEntity>(TEntity entity) where TEntity : class;

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
