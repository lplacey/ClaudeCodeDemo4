using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Authorization;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Domain;
using TomeFoundry.Domain.Comments;

namespace TomeFoundry.Application.Comments;

/// <summary>A comment as shown in the Comments panel.</summary>
/// <param name="IsMine">The current user wrote it, so may edit it.</param>
/// <param name="CanDelete">The author, or anyone who can edit the project.</param>
public sealed record CommentSummary(
    Guid Id,
    Guid ProjectId,
    ContentTarget TargetType,
    Guid TargetId,
    string TargetTitle,
    string? Quote,
    string Body,
    string AuthorName,
    bool IsResolved,
    DateTimeOffset CreatedUtc,
    bool IsMine,
    bool CanDelete);

/// <summary>
/// Comments on manuscript items, research and Story Bible entries (catalog 15.25, 2.18, 10.5). Adding and resolving
/// needs the Annotate permission, so the Annotate-only role in Phase 1.8 can comment without editing.
/// </summary>
public sealed class CommentService(IAppDbContext db, IProjectAuthorizer authorizer, ICurrentUser currentUser)
{
    public const int MaxBodyLength = 4000;
    public const int MaxQuoteLength = 1000;

    /// <summary>Comments in a project, or on one item, oldest first.</summary>
    public async Task<IReadOnlyList<CommentSummary>> ListAsync(
        Guid projectId, ContentTarget? targetType = null, Guid? targetId = null, bool includeResolved = true, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.View, cancellationToken);
        var canEdit = await authorizer.HasPermissionAsync(projectId, ProjectPermission.Edit, cancellationToken);
        var query = db.Comments.AsNoTracking().Where(c => c.ProjectId == projectId);
        if (targetType is { } type)
        {
            query = query.Where(c => c.TargetType == type);
        }

        if (targetId is { } target)
        {
            query = query.Where(c => c.TargetId == target);
        }

        if (!includeResolved)
        {
            query = query.Where(c => !c.IsResolved);
        }

        var rows = await query.OrderBy(c => c.CreatedUtc).ToListAsync(cancellationToken);
        var titles = await TitlesAsync(projectId, rows, cancellationToken);
        var userId = currentUser.UserId;
        return rows
            .Where(c => titles.ContainsKey(c.TargetId)) // the item was deleted
            .Select(c => new CommentSummary(c.Id, c.ProjectId, c.TargetType, c.TargetId, titles[c.TargetId], c.Quote, c.Body, c.AuthorName,
                c.IsResolved, c.CreatedUtc, c.OwnerId == userId, c.OwnerId == userId || canEdit))
            .ToList();
    }

    /// <summary>Ids of the open comments on an item, so the editor can highlight their passages.</summary>
    public async Task<IReadOnlyList<Guid>> OpenIdsAsync(ContentTarget targetType, Guid targetId, CancellationToken cancellationToken = default)
    {
        var projectId = await ProjectOfAsync(targetType, targetId, cancellationToken) ?? throw new NotFoundException("The item doesn't exist.");
        await authorizer.EnsureAsync(projectId, ProjectPermission.View, cancellationToken);
        return await db.Comments.AsNoTracking()
            .Where(c => c.ProjectId == projectId && c.TargetType == targetType && c.TargetId == targetId && !c.IsResolved)
            .Select(c => c.Id).ToListAsync(cancellationToken);
    }

    /// <summary>Adds a comment. With a <paramref name="quote"/> it is about a passage, which the editor then marks with the returned id.</summary>
    public async Task<Guid> AddAsync(
        Guid projectId, ContentTarget targetType, Guid targetId, string body, string? quote = null, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.Annotate, cancellationToken);
        if (!await TargetExistsAsync(projectId, targetType, targetId, cancellationToken))
        {
            throw new NotFoundException("The item being commented on doesn't exist.");
        }

        var comment = new Comment
        {
            Id = ManuscriptService.NewId(),
            ProjectId = projectId,
            TargetType = targetType,
            TargetId = targetId,
            Body = CleanBody(body),
            Quote = CleanQuote(quote),
            AuthorName = currentUser.DisplayName,
        };
        db.Comments.Add(comment);
        await db.SaveChangesAsync(cancellationToken);
        return comment.Id;
    }

    /// <summary>Only the author can change what a comment says.</summary>
    public async Task EditAsync(Guid id, string body, CancellationToken cancellationToken = default)
    {
        var comment = await LoadAsync(id, ProjectPermission.Annotate, cancellationToken);
        if (comment.OwnerId != currentUser.UserId)
        {
            throw new ForbiddenException("Only the person who wrote a comment can change it.");
        }

        comment.Body = CleanBody(body);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetResolvedAsync(Guid id, bool resolved, CancellationToken cancellationToken = default)
    {
        var comment = await LoadAsync(id, ProjectPermission.Annotate, cancellationToken);
        comment.IsResolved = resolved;
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The author, or anyone who can edit the project, can delete a comment.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var comment = await LoadAsync(id, ProjectPermission.Annotate, cancellationToken);
        if (comment.OwnerId != currentUser.UserId && !await authorizer.HasPermissionAsync(comment.ProjectId, ProjectPermission.Edit, cancellationToken))
        {
            throw new ForbiddenException("Only the person who wrote a comment, or an editor, can delete it.");
        }

        db.Comments.Remove(comment);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<Comment> LoadAsync(Guid id, ProjectPermission permission, CancellationToken cancellationToken)
    {
        var comment = await db.Comments.FirstOrDefaultAsync(c => c.Id == id, cancellationToken)
            ?? throw new NotFoundException("The comment doesn't exist.");
        await authorizer.EnsureAsync(comment.ProjectId, permission, cancellationToken);
        return comment;
    }

    private async Task<Guid?> ProjectOfAsync(ContentTarget type, Guid id, CancellationToken cancellationToken) => type switch
    {
        ContentTarget.Manuscript => await db.ManuscriptNodes.Where(n => n.Id == id).Select(n => (Guid?)n.ProjectId).FirstOrDefaultAsync(cancellationToken),
        ContentTarget.Research => await db.ResearchItems.Where(r => r.Id == id).Select(r => (Guid?)r.ProjectId).FirstOrDefaultAsync(cancellationToken),
        _ => await db.StoryElements.Where(e => e.Id == id).Select(e => (Guid?)e.ProjectId).FirstOrDefaultAsync(cancellationToken),
    };

    private Task<bool> TargetExistsAsync(Guid projectId, ContentTarget type, Guid id, CancellationToken cancellationToken) => type switch
    {
        ContentTarget.Manuscript => db.ManuscriptNodes.AnyAsync(n => n.Id == id && n.ProjectId == projectId, cancellationToken),
        ContentTarget.Research => db.ResearchItems.AnyAsync(r => r.Id == id && r.ProjectId == projectId, cancellationToken),
        _ => db.StoryElements.AnyAsync(e => e.Id == id && e.ProjectId == projectId, cancellationToken),
    };

    /// <summary>Titles of the commented items that still exist.</summary>
    private async Task<Dictionary<Guid, string>> TitlesAsync(Guid projectId, List<Comment> comments, CancellationToken cancellationToken)
    {
        List<Guid> Ids(ContentTarget type) => comments.Where(c => c.TargetType == type).Select(c => c.TargetId).Distinct().ToList();
        var nodes = Ids(ContentTarget.Manuscript);
        var research = Ids(ContentTarget.Research);
        var elements = Ids(ContentTarget.StoryElement);
        var titles = new Dictionary<Guid, string>();
        if (nodes.Count > 0)
        {
            foreach (var n in await db.ManuscriptNodes.AsNoTracking().Where(n => n.ProjectId == projectId && nodes.Contains(n.Id))
                         .Select(n => new { n.Id, n.Title }).ToListAsync(cancellationToken))
            {
                titles[n.Id] = n.Title;
            }
        }

        if (research.Count > 0)
        {
            foreach (var r in await db.ResearchItems.AsNoTracking().Where(r => r.ProjectId == projectId && research.Contains(r.Id))
                         .Select(r => new { r.Id, r.Title }).ToListAsync(cancellationToken))
            {
                titles[r.Id] = r.Title;
            }
        }

        if (elements.Count > 0)
        {
            foreach (var e in await db.StoryElements.AsNoTracking().Where(e => e.ProjectId == projectId && elements.Contains(e.Id))
                         .Select(e => new { e.Id, e.Name }).ToListAsync(cancellationToken))
            {
                titles[e.Id] = e.Name;
            }
        }

        return titles;
    }

    private static string CleanBody(string? body)
    {
        var text = body?.Trim() ?? "";
        if (text.Length == 0)
        {
            throw new AppValidationException("Write something in the comment.");
        }

        if (text.Length > MaxBodyLength)
        {
            throw new AppValidationException($"A comment can be up to {MaxBodyLength:N0} characters.");
        }

        return text;
    }

    private static string? CleanQuote(string? quote)
    {
        var text = quote?.ReplaceLineEndings(" ").Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length <= MaxQuoteLength ? text : text[..(MaxQuoteLength - 1)] + "…";
    }
}
