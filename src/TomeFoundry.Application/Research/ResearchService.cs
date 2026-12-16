using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Authorization;
using TomeFoundry.Application.Formats;
using TomeFoundry.Application.Import;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Application.Media;
using TomeFoundry.Application.Search;
using TomeFoundry.Domain.Research;

namespace TomeFoundry.Application.Research;

/// <summary>
/// The research library (catalog section 7) and chapter/scene notes (3.16, 3.17): notes, images, PDFs, links and files,
/// each optionally linked to manuscript items. Every call is authorized against the owning project.
/// </summary>
public sealed class ResearchService(IAppDbContext db, IProjectAuthorizer authorizer, MediaService media, ISearchIndex searchIndex)
{
    public const int MaxUrlLength = 2000;
    private const int PreviewLength = 160;

    // ---------------------------------------------------------------- reading

    /// <summary>The project's research items, or only those linked to <paramref name="nodeId"/>. Notes come first, then by title.</summary>
    public async Task<IReadOnlyList<ResearchSummary>> ListAsync(Guid projectId, Guid? nodeId = null, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.View, cancellationToken);
        var links = await LiveLinks(projectId).Select(l => new { l.ResearchItemId, l.NodeId }).ToListAsync(cancellationToken);
        var linksByItem = links.GroupBy(l => l.ResearchItemId).ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)g.Select(l => l.NodeId).Distinct().ToList());

        var query = db.ResearchItems.AsNoTracking().Where(r => r.ProjectId == projectId && !r.IsStashed);
        if (nodeId is { } node)
        {
            var linked = links.Where(l => l.NodeId == node).Select(l => l.ResearchItemId).ToList();
            query = query.Where(r => linked.Contains(r.Id));
        }

        var rows = await query
            .Select(r => new
            {
                r.Id, r.Kind, r.Title, r.Url, r.MediaId, r.UpdatedUtc,
                HasNotes = r.PlainText != "",
                Preview = r.PlainText.Length > PreviewLength ? r.PlainText.Substring(0, PreviewLength) : r.PlainText,
            })
            .ToListAsync(cancellationToken);

        var mediaIds = rows.Where(r => r.MediaId != null).Select(r => r.MediaId!.Value).ToList();
        var files = await db.MediaAssets.AsNoTracking().Where(m => mediaIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => new { m.OriginalFileName, m.SizeBytes }, cancellationToken);

        return rows
            .OrderBy(r => r.Kind == ResearchKind.Note ? 0 : 1)
            .ThenBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(r =>
            {
                var file = r.MediaId is { } m ? files.GetValueOrDefault(m) : null;
                return new ResearchSummary(
                    r.Id, projectId, r.Kind, r.Title, r.Url, r.MediaId, file?.OriginalFileName, file?.SizeBytes ?? 0,
                    r.HasNotes, r.Preview.ReplaceLineEndings(" ").Trim(), linksByItem.GetValueOrDefault(r.Id) ?? [], r.UpdatedUtc);
            })
            .ToList();
    }

    public async Task<ResearchDetails> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var item = await LoadAsync(id, ProjectPermission.View, tracked: false, cancellationToken);
        var nodeIds = await LiveLinks(item.ProjectId).Where(l => l.ResearchItemId == id).Select(l => l.NodeId).Distinct().ToListAsync(cancellationToken);
        var file = item.MediaId is { } mediaId
            ? await db.MediaAssets.AsNoTracking().Where(m => m.Id == mediaId)
                .Select(m => new { m.OriginalFileName, m.ContentType, m.SizeBytes }).FirstOrDefaultAsync(cancellationToken)
            : null;
        return new ResearchDetails(
            item.Id, item.ProjectId, item.Kind, item.Title, item.Url, item.MediaId, file?.OriginalFileName, file?.ContentType,
            file?.SizeBytes ?? 0, item.ContentJson, nodeIds, item.UpdatedUtc);
    }

    // ---------------------------------------------------------------- creating

    /// <summary>A new note (catalog 7.2), linked to the chapter or scene when one is given (3.16, 3.17).</summary>
    public async Task<Guid> CreateNoteAsync(Guid projectId, string? title = null, Guid? nodeId = null, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.Edit, cancellationToken);
        await EnsureNodeAsync(projectId, nodeId, cancellationToken);
        var item = new ResearchItem
        {
            ProjectId = projectId,
            Kind = ResearchKind.Note,
            Title = CleanTitle(title, await DefaultNoteTitleAsync(nodeId, cancellationToken)),
        };
        return await AddAsync(item, nodeId, cancellationToken);
    }

    /// <summary>A bookmarked web address (catalog 7.6).</summary>
    public async Task<Guid> CreateLinkAsync(Guid projectId, string url, string? title = null, Guid? nodeId = null, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.Edit, cancellationToken);
        await EnsureNodeAsync(projectId, nodeId, cancellationToken);
        var uri = NormalizeUrl(url);
        var item = new ResearchItem
        {
            ProjectId = projectId,
            Kind = ResearchKind.Link,
            Url = uri.ToString(),
            Title = CleanTitle(title, uri.Host),
        };
        return await AddAsync(item, nodeId, cancellationToken);
    }

    /// <summary>An uploaded image, PDF or other file (catalog 7.7, 7.10, 7.11). The kind follows the file's contents.</summary>
    public async Task<Guid> UploadAsync(Guid projectId, Stream content, string fileName, Guid? nodeId = null, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.Edit, cancellationToken);
        await EnsureNodeAsync(projectId, nodeId, cancellationToken);
        var asset = await media.SaveFileAsync(projectId, content, fileName, cancellationToken);
        var item = new ResearchItem
        {
            ProjectId = projectId,
            Kind = KindFor(asset.ContentType),
            MediaId = asset.Id,
            Title = CleanTitle(Path.GetFileNameWithoutExtension(fileName), "Untitled file"),
        };
        return await AddAsync(item, nodeId, cancellationToken);
    }

    // ---------------------------------------------------------------- changing

    public async Task RenameAsync(Guid id, string title, CancellationToken cancellationToken = default)
    {
        var item = await LoadAsync(id, ProjectPermission.Edit, tracked: true, cancellationToken);
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new AppValidationException("A title is required.");
        }

        var clean = CleanTitle(title, item.Title);
        await ConcurrencyRetry.SaveAsync(db, item, r => r.Title = clean, cancellationToken);
        searchIndex.Upsert(SearchDocuments.ForResearch(item));
    }

    public async Task SetUrlAsync(Guid id, string url, CancellationToken cancellationToken = default)
    {
        var item = await LoadAsync(id, ProjectPermission.Edit, tracked: true, cancellationToken);
        if (item.Kind != ResearchKind.Link)
        {
            throw new AppValidationException("Only links have an address.");
        }

        item.Url = NormalizeUrl(url).ToString();
        await db.SaveChangesAsync(cancellationToken);
        searchIndex.Upsert(SearchDocuments.ForResearch(item));
    }

    /// <summary>Autosave target for the item's notes.</summary>
    public async Task<DateTimeOffset> SaveContentAsync(Guid id, ContentUpdate update, CancellationToken cancellationToken = default)
    {
        var item = await LoadAsync(id, ProjectPermission.Edit, tracked: true, cancellationToken);
        ManuscriptService.ValidateDocument(update);
        await ConcurrencyRetry.SaveAsync(db, item, r =>
        {
            r.ContentJson = update.ContentJson;
            r.PlainText = update.PlainText ?? "";
            r.UpdatedUtc = DateTimeOffset.UtcNow;
        }, cancellationToken);
        searchIndex.Upsert(SearchDocuments.ForResearch(item));
        return item.UpdatedUtc;
    }

    /// <summary>Links the item to a chapter, scene or other manuscript item (catalog 7.3, 7.4). Linking twice does nothing.</summary>
    public async Task AttachAsync(Guid id, Guid nodeId, CancellationToken cancellationToken = default)
    {
        var item = await LoadAsync(id, ProjectPermission.Edit, tracked: false, cancellationToken);
        await EnsureNodeAsync(item.ProjectId, nodeId, cancellationToken);
        if (!await db.ResearchLinks.AnyAsync(l => l.ResearchItemId == id && l.NodeId == nodeId, cancellationToken))
        {
            db.ResearchLinks.Add(new ResearchLink { ProjectId = item.ProjectId, ResearchItemId = id, NodeId = nodeId });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task DetachAsync(Guid id, Guid nodeId, CancellationToken cancellationToken = default)
    {
        await LoadAsync(id, ProjectPermission.Edit, tracked: false, cancellationToken);
        foreach (var link in await db.ResearchLinks.Where(l => l.ResearchItemId == id && l.NodeId == nodeId).ToListAsync(cancellationToken))
        {
            db.ResearchLinks.Remove(link);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Soft-deletes the item and its links, and removes its file from the file store.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var item = await LoadAsync(id, ProjectPermission.Edit, tracked: true, cancellationToken);
        db.ResearchItems.Remove(item);
        foreach (var link in await db.ResearchLinks.Where(l => l.ResearchItemId == id).ToListAsync(cancellationToken))
        {
            db.ResearchLinks.Remove(link);
        }

        await db.SaveChangesAsync(cancellationToken);
        searchIndex.Delete(id);
        if (item.MediaId is { } mediaId)
        {
            await media.DeleteAsync(mediaId, cancellationToken);
        }
    }

    // ---------------------------------------------------------------- import

    /// <summary>Adds research and document notes from an import (Scrivener). Returns the number of items created.</summary>
    internal async Task<int> AddImportedAsync(
        Guid projectId, ImportedManuscript imported, IReadOnlyDictionary<ImportedNode, Guid> nodeIds, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.Edit, cancellationToken);
        var count = 0;
        foreach (var research in imported.Research)
        {
            var item = new ResearchItem { ProjectId = projectId, Kind = research.Kind, Title = CleanTitle(research.Title, "Untitled") };
            if (research.Data is { Length: > 0 } data)
            {
                using var stream = new MemoryStream(data, writable: false);
                try
                {
                    var asset = await media.SaveFileAsync(projectId, stream, research.FileName ?? item.Title, cancellationToken);
                    item.MediaId = asset.Id;
                    item.Kind = KindFor(asset.ContentType);
                }
                catch (AppValidationException ex)
                {
                    imported.Warnings.Add($"Research file “{item.Title}” was skipped: {ex.Message}");
                    continue;
                }
            }
            else if (research.Kind == ResearchKind.Link && research.Url is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                item.Url = uri.ToString();
            }
            else if (research.Kind != ResearchKind.Note)
            {
                continue;
            }

            SetNotes(item, research.Notes);
            db.ResearchItems.Add(item);
            count++;
        }

        foreach (var (node, nodeId) in nodeIds)
        {
            if (node.Notes is { } notes && !Pm.IsEmpty(notes))
            {
                var item = new ResearchItem { ProjectId = projectId, Kind = ResearchKind.Note, Title = CleanTitle($"Notes: {node.Title}", "Notes") };
                SetNotes(item, notes);
                db.ResearchItems.Add(item);
                db.ResearchLinks.Add(new ResearchLink { ProjectId = projectId, ResearchItemId = item.Id, NodeId = nodeId });
                count++;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        searchIndex.UpsertMany(db.ResearchItems.Local.Where(r => r.ProjectId == projectId).Select(SearchDocuments.ForResearch).ToList());
        return count;
    }

    // ---------------------------------------------------------------- stash (catalog 7.19, 7.20)

    /// <summary>Ideas and snippets in the Stash, newest first.</summary>
    public async Task<IReadOnlyList<ResearchSummary>> ListStashedAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.View, cancellationToken);
        var rows = await db.ResearchItems.AsNoTracking().Where(r => r.ProjectId == projectId && r.IsStashed)
            .OrderByDescending(r => r.UpdatedUtc)
            .Select(r => new
            {
                r.Id, r.Kind, r.Title, r.Url, r.MediaId, r.UpdatedUtc,
                HasNotes = r.PlainText != "",
                Preview = r.PlainText.Length > PreviewLength ? r.PlainText.Substring(0, PreviewLength) : r.PlainText,
            })
            .ToListAsync(cancellationToken);
        return rows.Select(r => new ResearchSummary(r.Id, projectId, r.Kind, r.Title, r.Url, r.MediaId, null, 0, r.HasNotes,
            r.Preview.ReplaceLineEndings(" ").Trim(), [], r.UpdatedUtc)).ToList();
    }

    /// <summary>A new idea or snippet: a note that starts in the Stash.</summary>
    public async Task<Guid> CreateIdeaAsync(Guid projectId, string? title = null, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.Edit, cancellationToken);
        var item = new ResearchItem { ProjectId = projectId, Kind = ResearchKind.Note, Title = CleanTitle(title, "New idea"), IsStashed = true };
        return await AddAsync(item, null, cancellationToken);
    }

    /// <summary>Moves an item between the research library and the Stash.</summary>
    public async Task SetStashedAsync(Guid id, bool stashed, CancellationToken cancellationToken = default)
    {
        var item = await LoadAsync(id, ProjectPermission.Edit, tracked: true, cancellationToken);
        item.IsStashed = stashed;
        await db.SaveChangesAsync(cancellationToken);
    }

    // ---------------------------------------------------------------- internals

    internal static ResearchKind KindFor(string contentType) => contentType switch
    {
        "application/pdf" => ResearchKind.Pdf,
        _ when contentType.StartsWith("image/", StringComparison.Ordinal) => ResearchKind.Image,
        _ => ResearchKind.File,
    };

    /// <summary>Accepts "example.com/page" as https://example.com/page; only http and https addresses are allowed.</summary>
    internal static Uri NormalizeUrl(string url)
    {
        var text = url?.Trim() ?? "";
        if (text.Length == 0)
        {
            throw new AppValidationException("Enter a web address.");
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        if (text.Length > MaxUrlLength
            || !Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host))
        {
            throw new AppValidationException("Enter a web address starting with http:// or https://.");
        }

        return uri;
    }

    private IQueryable<ResearchLink> LiveLinks(Guid projectId) =>
        db.ResearchLinks.Where(l => l.ProjectId == projectId && db.ManuscriptNodes.Any(n => n.Id == l.NodeId));

    private async Task<Guid> AddAsync(ResearchItem item, Guid? nodeId, CancellationToken cancellationToken)
    {
        item.Id = ManuscriptService.NewId();
        db.ResearchItems.Add(item);
        if (nodeId is { } node)
        {
            db.ResearchLinks.Add(new ResearchLink { ProjectId = item.ProjectId, ResearchItemId = item.Id, NodeId = node });
        }

        await db.SaveChangesAsync(cancellationToken);
        searchIndex.Upsert(SearchDocuments.ForResearch(item));
        return item.Id;
    }

    private async Task EnsureNodeAsync(Guid projectId, Guid? nodeId, CancellationToken cancellationToken)
    {
        if (nodeId is { } id && !await db.ManuscriptNodes.AnyAsync(n => n.Id == id && n.ProjectId == projectId, cancellationToken))
        {
            throw new NotFoundException("The manuscript item doesn't exist.");
        }
    }

    private async Task<string> DefaultNoteTitleAsync(Guid? nodeId, CancellationToken cancellationToken)
    {
        var nodeTitle = nodeId is { } id
            ? await db.ManuscriptNodes.Where(n => n.Id == id).Select(n => n.Title).FirstOrDefaultAsync(cancellationToken)
            : null;
        return nodeTitle is null ? "New note" : $"Note: {nodeTitle}";
    }

    private async Task<ResearchItem> LoadAsync(Guid id, ProjectPermission permission, bool tracked, CancellationToken cancellationToken)
    {
        var query = tracked ? db.ResearchItems : db.ResearchItems.AsNoTracking();
        var item = await query.FirstOrDefaultAsync(r => r.Id == id, cancellationToken)
            ?? throw new NotFoundException("The research item doesn't exist.");
        await authorizer.EnsureAsync(item.ProjectId, permission, cancellationToken);
        return item;
    }

    private static void SetNotes(ResearchItem item, List<PmNode> notes)
    {
        item.Id = item.Id == Guid.Empty ? ManuscriptService.NewId() : item.Id;
        if (notes.Count > 0)
        {
            var update = new ContentUpdate(Pm.ToJson(notes), Pm.PlainText(notes));
            ManuscriptService.ValidateDocument(update);
            item.ContentJson = update.ContentJson;
            item.PlainText = update.PlainText;
        }
    }

    private static string CleanTitle(string? title, string fallback)
    {
        var text = string.IsNullOrWhiteSpace(title) ? fallback : title.Trim();
        return text.Length <= 200 ? text : text[..200];
    }
}
