using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Authorization;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Application.Media;
using TomeFoundry.Application.Search;
using TomeFoundry.Application.Styles;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Projects;

namespace TomeFoundry.Application.Projects;

public sealed class ProjectService(
    IAppDbContext db,
    ICurrentUser currentUser,
    IProjectAuthorizer authorizer,
    ISearchIndex searchIndex,
    MediaService mediaService)
{
    private const string SearchKind = "project";

    /// <summary>Projects the current user can view, favorites first, most recently updated next.</summary>
    public async Task<IReadOnlyList<ProjectSummary>> ListAsync(
        string? search = null, bool includeArchived = false, CancellationToken cancellationToken = default)
    {
        var userId = currentUser.UserId;
        var query = db.ProjectMembers
            .Where(m => m.UserId == userId)
            .Where(m => m.Role == ProjectRole.Owner || m.Project!.Visibility == ProjectVisibility.Shared)
            .Select(m => new { m.Role, Project = m.Project! });

        if (!includeArchived)
        {
            query = query.Where(x => !x.Project.IsArchived);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var accessibleIds = await query.Select(x => x.Project.Id).ToListAsync(cancellationToken);
            var hitIds = searchIndex.Search(search, accessibleIds).Select(h => h.ProjectId).Distinct().ToList();
            query = query.Where(x => hitIds.Contains(x.Project.Id));
        }

        var rows = await query
            .OrderByDescending(x => x.Project.IsFavorite)
            .ThenByDescending(x => x.Project.UpdatedUtc)
            .Select(x => new ProjectSummary(
                x.Project.Id, x.Project.Title, x.Project.Genre, x.Project.Author, x.Project.Status,
                x.Project.IsFavorite, x.Project.IsArchived, x.Project.CoverMediaId, x.Role, x.Project.UpdatedUtc))
            .ToListAsync(cancellationToken);
        return rows;
    }

    public async Task<ProjectDetails> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(id, ProjectPermission.View, cancellationToken);
        var userId = currentUser.UserId;
        return await db.ProjectMembers
            .Where(m => m.ProjectId == id && m.UserId == userId)
            .Select(m => new ProjectDetails(
                m.Project!.Id, m.Project.Title, m.Project.Genre, m.Project.Author, m.Project.Description,
                m.Project.Status, m.Project.IsFavorite, m.Project.IsArchived, m.Project.CoverMediaId,
                m.Project.Visibility, m.Role, m.Project.RowVersion))
            .FirstAsync(cancellationToken);
    }

    /// <param name="withDefaultManuscript">False for imports, which bring their own chapters (the three sections are still created).</param>
    public async Task<Guid> CreateAsync(ProjectInput input, CancellationToken cancellationToken = default, bool withDefaultManuscript = true)
    {
        Validate(input);
        var project = new Project();
        Apply(input, project);
        project.Members.Add(new ProjectMember { UserId = currentUser.UserId, Role = ProjectRole.Owner });
        db.Projects.Add(project);

        // Every project starts with a manuscript (title page, Chapter 1 / Scene 1, About the Author) and a style sheet.
        db.ManuscriptNodes.AddRange(withDefaultManuscript
            ? ManuscriptService.CreateDefaultStructure(project.Id)
            : ManuscriptService.CreateDefaultStructure(project.Id).Where(n => n.NodeType.IsContainer()));
        db.ProjectStyles.AddRange(StyleService.CreateDefaults(project.Id));
        await db.SaveChangesAsync(cancellationToken);
        Index(project);
        return project.Id;
    }

    /// <param name="rowVersion">The version the user started editing; a mismatch raises <see cref="ConcurrencyException"/>.</param>
    public async Task UpdateAsync(Guid id, ProjectInput input, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(id, ProjectPermission.Edit, cancellationToken);
        Validate(input);
        var project = await db.Projects.FirstAsync(p => p.Id == id, cancellationToken);
        db.Entry(project).Property(p => p.RowVersion).OriginalValue = rowVersion;
        Apply(input, project);
        await SaveWithConcurrencyCheckAsync(cancellationToken);
        Index(project);
    }

    public async Task SetFavoriteAsync(Guid id, bool isFavorite, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(id, ProjectPermission.Edit, cancellationToken);
        var project = await db.Projects.FirstAsync(p => p.Id == id, cancellationToken);
        project.IsFavorite = isFavorite;
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Soft delete. Only the owner may delete a project.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(id, ProjectPermission.Manage, cancellationToken);
        var project = await db.Projects.FirstAsync(p => p.Id == id, cancellationToken);
        db.Projects.Remove(project);
        await db.SaveChangesAsync(cancellationToken);
        searchIndex.Delete(id);
    }

    public async Task<Guid> SetCoverAsync(Guid id, Stream content, string fileName, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(id, ProjectPermission.Edit, cancellationToken);
        var asset = await mediaService.SaveImageAsync(id, content, fileName, cancellationToken);
        var project = await db.Projects.FirstAsync(p => p.Id == id, cancellationToken);
        var previous = project.CoverMediaId;
        project.CoverMediaId = asset.Id;
        await db.SaveChangesAsync(cancellationToken);
        if (previous is { } old)
        {
            await mediaService.DeleteAsync(old, cancellationToken);
        }

        return asset.Id;
    }

    private async Task SaveWithConcurrencyCheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConcurrencyException("This project was changed by someone else. Reload it and apply your changes again.");
        }
    }

    private void Index(Project project) =>
        searchIndex.Upsert(new SearchDocument(
            project.Id, project.Id, SearchKind, project.Title,
            string.Join('\n', new[] { project.Genre, project.Author, project.Description }.Where(s => !string.IsNullOrWhiteSpace(s)))));

    private static void Apply(ProjectInput input, Project project)
    {
        project.Title = input.Title.Trim();
        project.Genre = Normalize(input.Genre);
        project.Author = Normalize(input.Author);
        project.Description = Normalize(input.Description);
        project.Status = input.Status;
        project.IsFavorite = input.IsFavorite;
        project.IsArchived = input.IsArchived;
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void Validate(ProjectInput input)
    {
        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(input, new ValidationContext(input), results, validateAllProperties: true)
            || string.IsNullOrWhiteSpace(input.Title))
        {
            throw new AppValidationException(results.FirstOrDefault()?.ErrorMessage ?? "A title is required.");
        }
    }
}
