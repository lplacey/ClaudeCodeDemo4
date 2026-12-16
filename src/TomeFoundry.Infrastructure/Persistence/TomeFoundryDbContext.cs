using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Domain;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Media;
using TomeFoundry.Domain.Preferences;
using TomeFoundry.Domain.Projects;
using TomeFoundry.Domain.Research;
using TomeFoundry.Domain.Styles;
using TomeFoundry.Domain.Workspace;

namespace TomeFoundry.Infrastructure.Persistence;

public class TomeFoundryDbContext(DbContextOptions<TomeFoundryDbContext> options, ICurrentUser? currentUser = null)
    : DbContext(options), IAppDbContext
{
    public DbSet<Project> Projects => Set<Project>();

    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();

    public DbSet<MediaAsset> MediaAssets => Set<MediaAsset>();

    public DbSet<WorkspaceLayout> WorkspaceLayouts => Set<WorkspaceLayout>();

    public DbSet<ManuscriptNode> ManuscriptNodes => Set<ManuscriptNode>();

    public DbSet<ManuscriptContent> ManuscriptContents => Set<ManuscriptContent>();

    public DbSet<ProjectStyle> ProjectStyles => Set<ProjectStyle>();

    public DbSet<UserPreferences> UserPreferences => Set<UserPreferences>();

    public DbSet<ResearchItem> ResearchItems => Set<ResearchItem>();

    public DbSet<ResearchLink> ResearchLinks => Set<ResearchLink>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Project>(e =>
        {
            e.Property(p => p.Title).HasMaxLength(200).IsRequired();
            e.Property(p => p.Genre).HasMaxLength(100);
            e.Property(p => p.Author).HasMaxLength(200);
            e.Property(p => p.Description).HasMaxLength(4000);
            e.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(p => p.Visibility).HasConversion<string>().HasMaxLength(20);
            e.HasMany(p => p.Members).WithOne(m => m.Project).HasForeignKey(m => m.ProjectId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProjectMember>(e =>
        {
            e.Property(m => m.Role).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(m => new { m.ProjectId, m.UserId }).IsUnique().HasFilter("[IsDeleted] = 0");
            e.HasIndex(m => m.UserId);

            // Hide memberships of deleted projects as well as deleted memberships.
            e.HasQueryFilter(m => !m.IsDeleted && !m.Project!.IsDeleted);
        });

        modelBuilder.Entity<MediaAsset>(e =>
        {
            e.Property(m => m.OriginalFileName).HasMaxLength(260);
            e.Property(m => m.ContentType).HasMaxLength(100);
            e.Property(m => m.RelativePath).HasMaxLength(400);
            e.HasIndex(m => m.ProjectId);
        });

        modelBuilder.Entity<WorkspaceLayout>(e => e.HasIndex(l => new { l.OwnerId, l.ProjectId }));

        modelBuilder.Entity<ManuscriptNode>(e =>
        {
            e.Property(n => n.Title).HasMaxLength(200).IsRequired();
            e.Property(n => n.NodeType).HasConversion<string>().HasMaxLength(20);
            e.Property(n => n.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(n => n.Summary).HasMaxLength(4000);
            e.HasIndex(n => new { n.ProjectId, n.ParentId, n.SortOrder });
            e.HasOne<Project>().WithMany().HasForeignKey(n => n.ProjectId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ManuscriptContent>(e =>
        {
            e.HasIndex(c => c.NodeId).IsUnique().HasFilter("[IsDeleted] = 0");
            e.HasIndex(c => c.ProjectId);
        });

        modelBuilder.Entity<ProjectStyle>(e =>
        {
            e.Property(s => s.Name).HasMaxLength(60).IsRequired();
            e.Property(s => s.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(s => s.Alignment).HasConversion<string>().HasMaxLength(20);
            e.Property(s => s.FontKey).HasMaxLength(40);
            e.Property(s => s.Color).HasMaxLength(7);
            e.HasIndex(s => new { s.ProjectId, s.Kind, s.SortOrder });
        });

        modelBuilder.Entity<UserPreferences>(e => e.Property(p => p.Json).HasMaxLength(8000));

        modelBuilder.Entity<ResearchItem>(e =>
        {
            e.Property(r => r.Title).HasMaxLength(200).IsRequired();
            e.Property(r => r.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(r => r.Url).HasMaxLength(2000);
            e.HasIndex(r => r.ProjectId);
            e.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ResearchLink>(e =>
        {
            e.HasIndex(l => new { l.ProjectId, l.NodeId });
            e.HasIndex(l => l.ResearchItemId);
        });

        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(t => typeof(EntityBase).IsAssignableFrom(t.ClrType)))
        {
            var entity = modelBuilder.Entity(entityType.ClrType);
            entity.Property(nameof(EntityBase.RowVersion)).IsRowVersion();
            entity.HasIndex(nameof(EntityBase.OwnerId));

            if (entityType.ClrType != typeof(ProjectMember))
            {
                // e => !e.IsDeleted
                var parameter = Expression.Parameter(entityType.ClrType, "e");
                var body = Expression.Not(Expression.Property(parameter, nameof(EntityBase.IsDeleted)));
                entity.HasQueryFilter(Expression.Lambda(body, parameter));
            }
        }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampEntities();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampEntities();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>Sets audit timestamps and owner, and turns deletes into soft deletes.</summary>
    private void StampEntities()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in ChangeTracker.Entries<EntityBase>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreatedUtc = now;
                    entry.Entity.UpdatedUtc = now;
                    if (entry.Entity.OwnerId == Guid.Empty && currentUser is not null)
                    {
                        entry.Entity.OwnerId = currentUser.UserId;
                    }

                    break;
                case EntityState.Modified:
                    entry.Entity.UpdatedUtc = now;
                    break;
                case EntityState.Deleted:
                    entry.State = EntityState.Modified;
                    entry.Entity.IsDeleted = true;
                    entry.Entity.UpdatedUtc = now;
                    break;
            }
        }
    }
}
