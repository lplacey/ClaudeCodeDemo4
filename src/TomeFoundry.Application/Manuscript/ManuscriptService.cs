using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ValueGeneration;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Authorization;
using TomeFoundry.Application.Formats;
using TomeFoundry.Application.Goals;
using TomeFoundry.Application.Import;
using TomeFoundry.Application.Search;
using TomeFoundry.Application.Versioning;
using TomeFoundry.Domain;
using TomeFoundry.Domain.Manuscript;

namespace TomeFoundry.Application.Manuscript;

/// <summary>
/// The manuscript tree (catalog section 3) and its documents. Every call is authorized against the owning project.
/// Stashed items (3.11) stay in the table but are left out of the tree; deleted items can be restored (16.17).
/// </summary>
public sealed class ManuscriptService(IAppDbContext db, IProjectAuthorizer authorizer, ISearchIndex searchIndex, WritingActivity activity)
{
    /// <summary>How long deleted items are offered for restoring.</summary>
    public static readonly TimeSpan DeletedRetention = TimeSpan.FromDays(30);

    /// <summary>Items deleted together (an item and everything beneath it) share a timestamp within this window.</summary>
    private static readonly TimeSpan DeleteBatchWindow = TimeSpan.FromSeconds(5);

    /// <summary>Upper limit for one document's stored JSON (roughly a very long chapter).</summary>
    public const int MaxContentLength = 8_000_000;

    private static readonly SequentialGuidValueGenerator IdGenerator = new();
    private static readonly ManuscriptNodeType[] SectionOrder =
        [ManuscriptNodeType.FrontMatter, ManuscriptNodeType.Body, ManuscriptNodeType.BackMatter];

    // ---------------------------------------------------------------- reading

    public async Task<ManuscriptTree> GetTreeAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.View, cancellationToken);
        await EnsureStructureAsync(projectId, cancellationToken);
        var rows = await db.ManuscriptNodes.AsNoTracking()
            .Where(n => n.ProjectId == projectId && !n.IsStashed)
            .Select(n => new FlatNode(n.Id, n.ParentId, n.NodeType, n.Title, n.SortOrder, n.Status, n.Summary != null && n.Summary != "", n.IsFavorite, n.WordCount))
            .ToListAsync(cancellationToken);
        return BuildTree(rows);
    }

    /// <summary>Every item's summary, for the outline and corkboard (catalog 4.1, 4.3). Items without one are left out.</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> GetSummariesAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.View, cancellationToken);
        return await db.ManuscriptNodes.AsNoTracking()
            .Where(n => n.ProjectId == projectId && n.Summary != null && n.Summary != "")
            .ToDictionaryAsync(n => n.Id, n => n.Summary!, cancellationToken);
    }

    public async Task<NodeDetails> GetDetailsAsync(Guid nodeId, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.View, tracked: false, cancellationToken);
        return ToDetails(node);
    }

    public async Task<NodeContent> GetContentAsync(Guid nodeId, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.View, tracked: false, cancellationToken);
        var json = await db.ManuscriptContents.AsNoTracking()
            .Where(c => c.NodeId == nodeId).Select(c => c.ContentJson).FirstOrDefaultAsync(cancellationToken);
        return new NodeContent(node.Id, node.Title, node.NodeType, 0, json ?? "");
    }

    /// <summary>The node and every document beneath it, in reading order, for the continuous view (catalog 2.21, 3.22).</summary>
    public async Task<IReadOnlyList<NodeContent>> GetDocumentsAsync(Guid nodeId, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.View, tracked: false, cancellationToken);
        var tree = await GetTreeAsync(node.ProjectId, cancellationToken);
        var subtree = tree.Subtree(nodeId).Where(n => !n.NodeType.IsContainer()).ToList();
        var ids = subtree.Select(n => n.Id).ToList();
        var contents = await db.ManuscriptContents.AsNoTracking()
            .Where(c => ids.Contains(c.NodeId))
            .ToDictionaryAsync(c => c.NodeId, c => c.ContentJson, cancellationToken);
        var baseDepth = tree.Find(nodeId)!.Depth;
        return subtree.Select(n => new NodeContent(n.Id, n.Title, n.NodeType, n.Depth - baseDepth, contents.GetValueOrDefault(n.Id, ""))).ToList();
    }

    // ---------------------------------------------------------------- structure changes

    /// <summary>Adds a node. Without a parent, pages go to front matter and everything else to the manuscript.</summary>
    public async Task<Guid> CreateAsync(
        Guid projectId, ManuscriptNodeType type, Guid? parentId = null, Guid? afterSiblingId = null, string? title = null,
        CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.Edit, cancellationToken);
        await EnsureStructureAsync(projectId, cancellationToken);
        var nodes = await LoadProjectNodesAsync(projectId, cancellationToken);

        var parent = parentId is { } pid
            ? nodes.GetValueOrDefault(pid) ?? throw new NotFoundException("The parent item doesn't exist.")
            : nodes.Values.First(n => n.NodeType == (type == ManuscriptNodeType.Page ? ManuscriptNodeType.FrontMatter : ManuscriptNodeType.Body));
        if (ManuscriptRules.Check(type, Ancestors(parent, nodes, includeSelf: true)) is { } problem)
        {
            throw new AppValidationException(problem);
        }

        var siblings = Children(parent.Id, nodes);
        var index = afterSiblingId is { } after && siblings.FindIndex(s => s.Id == after) is var i and >= 0 ? i + 1 : siblings.Count;
        var node = new ManuscriptNode
        {
            Id = NewId(),
            ProjectId = projectId,
            ParentId = parent.Id,
            NodeType = type,
            Title = string.IsNullOrWhiteSpace(title) ? DefaultTitle(type, parent, nodes) : Clean(title, 200),
        };
        db.ManuscriptNodes.Add(node);
        siblings.Insert(index, node);
        Renumber(siblings);
        await SaveStructureAsync(cancellationToken);
        searchIndex.Upsert(SearchDocuments.ForNode(node, null));
        return node.Id;
    }

    /// <summary>Moves a node (with everything beneath it) under a new parent at the given position (catalog 3.7).</summary>
    public async Task MoveAsync(Guid nodeId, Guid newParentId, int index, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.Edit, tracked: true, cancellationToken);
        var nodes = await LoadProjectNodesAsync(node.ProjectId, cancellationToken);
        node = nodes[nodeId];
        var parent = nodes.GetValueOrDefault(newParentId) ?? throw new NotFoundException("The destination doesn't exist.");
        if (node.NodeType.IsContainer())
        {
            throw new AppValidationException("Front matter, the manuscript and back matter can't be moved.");
        }

        // The destination may not be the node itself or anything beneath it.
        if (IsAncestor(node.Id, parent, nodes))
        {
            throw new AppValidationException("An item can't be moved inside itself.");
        }

        ValidateSubtree(node, Ancestors(parent, nodes, includeSelf: true), nodes);

        var oldSiblings = Children(node.ParentId!.Value, nodes).Where(n => n.Id != node.Id).ToList();
        var newSiblings = node.ParentId == parent.Id ? oldSiblings : Children(parent.Id, nodes).Where(n => n.Id != node.Id).ToList();
        newSiblings.Insert(Math.Clamp(index, 0, newSiblings.Count), node);
        node.ParentId = parent.Id;
        Renumber(newSiblings);
        if (!ReferenceEquals(oldSiblings, newSiblings))
        {
            Renumber(oldSiblings);
        }

        await SaveStructureAsync(cancellationToken);
    }

    public async Task UpdateDetailsAsync(Guid nodeId, NodeDetailsInput input, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.Edit, tracked: true, cancellationToken);
        Validate(input);
        // The text may autosave at the same moment (it updates the word count on this row).
        await ConcurrencyRetry.SaveAsync(db, node, n =>
        {
            if (!n.NodeType.IsContainer())
            {
                n.Title = Clean(input.Title, 200);
            }

            n.Status = input.Status;
            n.Summary = string.IsNullOrWhiteSpace(input.Summary) ? null : input.Summary.Trim();
        }, cancellationToken);
        await ReindexAsync([node], cancellationToken);
    }

    public async Task RenameAsync(Guid nodeId, string title, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.Edit, tracked: true, cancellationToken);
        if (node.NodeType.IsContainer())
        {
            throw new AppValidationException("Front matter, the manuscript and back matter can't be renamed.");
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            throw new AppValidationException("A title is required.");
        }

        node.Title = Clean(title, 200);
        await db.SaveChangesAsync(cancellationToken);
        await ReindexAsync([node], cancellationToken);
    }

    public async Task SetStatusAsync(Guid nodeId, NodeStatus status, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.Edit, tracked: true, cancellationToken);
        node.Status = status;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetFavoriteAsync(Guid nodeId, bool isFavorite, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.Edit, tracked: true, cancellationToken);
        node.IsFavorite = isFavorite;
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Soft-deletes the node, everything beneath it, and their text.</summary>
    public async Task DeleteAsync(Guid nodeId, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.Edit, tracked: true, cancellationToken);
        if (node.NodeType.IsContainer())
        {
            throw new AppValidationException("Front matter, the manuscript and back matter can't be deleted.");
        }

        var nodes = await LoadProjectNodesAsync(node.ProjectId, cancellationToken);
        node = nodes[nodeId];
        var doomed = Descendants(node, nodes).Append(node).ToList();
        var ids = doomed.Select(n => n.Id).ToList();
        foreach (var n in doomed)
        {
            db.ManuscriptNodes.Remove(n);
        }

        foreach (var content in await db.ManuscriptContents.Where(c => ids.Contains(c.NodeId)).ToListAsync(cancellationToken))
        {
            db.ManuscriptContents.Remove(content);
        }

        Renumber(Children(node.ParentId!.Value, nodes).Where(n => n.Id != node.Id).ToList());
        await SaveStructureAsync(cancellationToken);
        foreach (var id in ids)
        {
            searchIndex.Delete(id);
        }
    }

    // ---------------------------------------------------------------- text

    /// <summary>
    /// Autosave target. Word and character counts are recalculated from the plain text, the change in words goes to
    /// the writer's session statistics, and the text as it was is kept as a snapshot when an editing session starts.
    /// </summary>
    public async Task<SaveResult> SaveContentAsync(Guid nodeId, ContentUpdate update, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.Edit, tracked: true, cancellationToken);
        var content = await FindContentAsync(node, cancellationToken);
        var wordsBefore = node.WordCount;
        if (content is not null && content.ContentJson != update.ContentJson)
        {
            await ContentHistory.CaptureBeforeEditAsync(db, ContentTarget.Manuscript, node.Id, node.ProjectId,
                new ContentUpdate(content.ContentJson, content.PlainText), activity.Now, cancellationToken);
        }

        ApplyContent(node, update, content);
        await activity.TrackAsync(node.ProjectId, wordsBefore, node.WordCount, cancellationToken);
        await SaveCountsAsync(node, cancellationToken);
        searchIndex.Upsert(SearchDocuments.ForNode(node, update.PlainText));
        return new SaveResult(node.WordCount, node.CharacterCount, node.UpdatedUtc);
    }

    /// <summary>
    /// Saves new text. The node row may be changed elsewhere at the same moment (moved on the corkboard, its summary
    /// edited in the outline); then the row is reloaded and only the counts are applied again, so the text still saves.
    /// </summary>
    private Task SaveCountsAsync(ManuscriptNode node, CancellationToken cancellationToken)
    {
        var (words, characters, updated) = (node.WordCount, node.CharacterCount, node.UpdatedUtc);
        return ConcurrencyRetry.SaveAsync(db, node, n =>
        {
            n.WordCount = words;
            n.CharacterCount = characters;
            n.UpdatedUtc = updated;
        }, cancellationToken);
    }

    /// <summary>
    /// Replaces a document's text without counting it as writing (restoring a snapshot). The caller has already
    /// authorized the change and kept the current text.
    /// </summary>
    internal async Task<SaveResult> ReplaceContentAsync(Guid nodeId, ContentUpdate update, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.Edit, tracked: true, cancellationToken);
        ApplyContent(node, update, await FindContentAsync(node, cancellationToken));
        await SaveCountsAsync(node, cancellationToken);
        searchIndex.Upsert(SearchDocuments.ForNode(node, update.PlainText));
        return new SaveResult(node.WordCount, node.CharacterCount, node.UpdatedUtc);
    }

    /// <summary>
    /// Splits a document at the cursor (catalog 3.8, 3.10): the node keeps the first part and a new node of the same
    /// type, placed right after it, receives the rest. Returns the new node's id.
    /// </summary>
    public async Task<Guid> SplitAsync(Guid nodeId, ContentUpdate first, ContentUpdate second, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.Edit, tracked: true, cancellationToken);
        if (node.NodeType.IsContainer())
        {
            throw new AppValidationException("This item has no text to split.");
        }

        var nodes = await LoadProjectNodesAsync(node.ProjectId, cancellationToken);
        node = nodes[nodeId];
        ApplyContent(node, first, await FindContentAsync(node, cancellationToken));

        var sibling = new ManuscriptNode
        {
            Id = NewId(),
            ProjectId = node.ProjectId,
            ParentId = node.ParentId,
            NodeType = node.NodeType,
            Title = Clean($"{node.Title} (continued)", 200),
            Status = node.Status,
        };
        db.ManuscriptNodes.Add(sibling);
        ApplyContent(sibling, second, null);

        var siblings = Children(node.ParentId!.Value, nodes);
        siblings.Insert(siblings.IndexOf(node) + 1, sibling);
        Renumber(siblings);
        await SaveStructureAsync(cancellationToken);
        searchIndex.UpsertMany([SearchDocuments.ForNode(node, first.PlainText), SearchDocuments.ForNode(sibling, second.PlainText)]);
        return sibling.Id;
    }

    /// <summary>
    /// Merges the next sibling of the same type into this node (catalog 3.9): its text is appended, its children
    /// move here, and the sibling is removed.
    /// </summary>
    public async Task MergeWithNextAsync(Guid nodeId, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.Edit, tracked: true, cancellationToken);
        var nodes = await LoadProjectNodesAsync(node.ProjectId, cancellationToken);
        node = nodes[nodeId];
        if (node.NodeType.IsContainer())
        {
            throw new AppValidationException("Sections can't be merged.");
        }

        var siblings = Children(node.ParentId!.Value, nodes);
        var next = siblings.ElementAtOrDefault(siblings.IndexOf(node) + 1);
        if (next is null || next.NodeType != node.NodeType)
        {
            throw new AppValidationException($"There's no following {ManuscriptRules.Name(node.NodeType)} to merge with.");
        }

        var mine = await FindContentAsync(node, cancellationToken);
        var theirs = await FindContentAsync(next, cancellationToken);
        var merged = new ContentUpdate(
            MergeDocuments(mine?.ContentJson, theirs?.ContentJson),
            string.Join('\n', new[] { mine?.PlainText, theirs?.PlainText }.Where(t => !string.IsNullOrEmpty(t))));
        ApplyContent(node, merged, mine);

        var children = Children(node.Id, nodes);
        children.AddRange(Children(next.Id, nodes));
        foreach (var child in children)
        {
            child.ParentId = node.Id;
        }

        Renumber(children);
        db.ManuscriptNodes.Remove(next);
        if (theirs is not null)
        {
            db.ManuscriptContents.Remove(theirs);
        }

        siblings.Remove(next);
        Renumber(siblings);
        await SaveStructureAsync(cancellationToken);
        searchIndex.Upsert(SearchDocuments.ForNode(node, merged.PlainText));
        searchIndex.Delete(next.Id);
    }

    // ---------------------------------------------------------------- import

    /// <summary>
    /// Adds an imported manuscript to the end of the project's front matter, manuscript and back matter (catalog 1.15,
    /// 16.8–16.11, 16.19). Types are first adjusted to the structure rules. Returns the id created for each imported item.
    /// </summary>
    internal async Task<Dictionary<ImportedNode, Guid>> AddImportedAsync(Guid projectId, ImportedManuscript imported, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.Edit, cancellationToken);
        await EnsureStructureAsync(projectId, cancellationToken);
        var nodes = await LoadProjectNodesAsync(projectId, cancellationToken);
        var ids = new Dictionary<ImportedNode, Guid>();
        var indexed = new List<SearchDocument>();

        void Add(IEnumerable<ImportedNode> items, ManuscriptNode parent, int sortOrder)
        {
            foreach (var item in items)
            {
                var node = new ManuscriptNode
                {
                    Id = NewId(),
                    ProjectId = projectId,
                    ParentId = parent.Id,
                    NodeType = item.Type,
                    Title = string.IsNullOrWhiteSpace(item.Title) ? "Untitled" : Clean(item.Title, 200),
                    Summary = string.IsNullOrWhiteSpace(item.Summary) ? null : Clean(item.Summary, 4000),
                    SortOrder = sortOrder++,
                };
                db.ManuscriptNodes.Add(node);
                ids[item] = node.Id;
                if (item.Blocks.Count > 0)
                {
                    try
                    {
                        ApplyContent(node, new ContentUpdate(Pm.ToJson(item.Blocks), Pm.PlainText(item.Blocks)), null);
                    }
                    catch (AppValidationException)
                    {
                        throw new AppValidationException($"“{node.Title}” is too large to import as one document. Split it in the original file and import again.");
                    }
                }

                indexed.Add(SearchDocuments.ForNode(node, item.Blocks.Count > 0 ? Pm.PlainText(item.Blocks) : null));
                Add(item.Children, node, 0);
            }
        }

        foreach (var (section, items) in new[]
        {
            (ManuscriptNodeType.FrontMatter, imported.FrontMatter),
            (ManuscriptNodeType.Body, imported.Body),
            (ManuscriptNodeType.BackMatter, imported.BackMatter),
        })
        {
            ImportStructure.Normalize(items, section);
            var parent = nodes.Values.First(n => n.ParentId == null && n.NodeType == section);
            Add(items, parent, Children(parent.Id, nodes).Count);
        }

        await db.SaveChangesAsync(cancellationToken);
        searchIndex.UpsertMany(indexed);
        return ids;
    }

    // ---------------------------------------------------------------- stash (catalog 3.11)

    /// <summary>Stashed items, newest first, with their word counts including everything beneath them.</summary>
    public async Task<IReadOnlyList<StashedNode>> ListStashedAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.View, cancellationToken);
        var nodes = await db.ManuscriptNodes.AsNoTracking().Where(n => n.ProjectId == projectId)
            .Select(n => new { n.Id, n.ParentId, n.NodeType, n.Title, n.WordCount, n.IsStashed, n.UpdatedUtc })
            .ToListAsync(cancellationToken);
        var stashed = nodes.Where(n => n.IsStashed).ToList();
        if (stashed.Count == 0)
        {
            return [];
        }

        var byParent = nodes.Where(n => n.ParentId is not null).ToLookup(n => n.ParentId!.Value);
        int Words(Guid id) => nodes.First(n => n.Id == id).WordCount + byParent[id].Sum(c => Words(c.Id));
        var ids = stashed.Select(n => n.Id).ToList();
        var previews = await db.ManuscriptContents.AsNoTracking().Where(c => ids.Contains(c.NodeId))
            .Select(c => new { c.NodeId, Text = c.PlainText.Length > 200 ? c.PlainText.Substring(0, 200) : c.PlainText })
            .ToDictionaryAsync(c => c.NodeId, c => c.Text, cancellationToken);
        return stashed
            .OrderByDescending(n => n.UpdatedUtc)
            .Select(n => new StashedNode(n.Id, n.NodeType, n.Title, Words(n.Id),
                previews.GetValueOrDefault(n.Id, "").ReplaceLineEndings(" ").Trim(), n.UpdatedUtc))
            .ToList();
    }

    /// <summary>Takes an item (and everything beneath it) out of the manuscript into the Stash.</summary>
    public async Task StashAsync(Guid nodeId, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.Edit, tracked: true, cancellationToken);
        if (node.NodeType.IsContainer())
        {
            throw new AppValidationException("Front matter, the manuscript and back matter can't be stashed.");
        }

        if (node.IsStashed)
        {
            return;
        }

        var nodes = await LoadProjectNodesAsync(node.ProjectId, cancellationToken);
        node = nodes[nodeId];
        node.IsStashed = true;
        Renumber(Children(node.ParentId!.Value, nodes));
        await SaveStructureAsync(cancellationToken);
    }

    /// <summary>
    /// Puts a stashed item back at the end of its old parent, or of the manuscript (pages: front matter) when the
    /// parent is gone or stashed itself. Returns the parent it went to.
    /// </summary>
    public async Task<Guid> UnstashAsync(Guid nodeId, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.Edit, tracked: true, cancellationToken);
        var nodes = await LoadProjectNodesAsync(node.ProjectId, cancellationToken);
        node = nodes[nodeId];
        if (!node.IsStashed)
        {
            return node.ParentId!.Value;
        }

        node.IsStashed = false;
        var parent = PlaceAtEnd(node, nodes);
        await SaveStructureAsync(cancellationToken);
        return parent;
    }

    // ---------------------------------------------------------------- content recovery (catalog 16.17)

    /// <summary>Items deleted in the last <see cref="DeletedRetention"/>, newest first. Items deleted with their parent are counted in it.</summary>
    public async Task<IReadOnlyList<DeletedItem>> ListDeletedAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.View, cancellationToken);
        var since = DateTimeOffset.UtcNow - DeletedRetention;
        var all = await db.ManuscriptNodes.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.ProjectId == projectId && (!n.IsDeleted || n.UpdatedUtc >= since))
            .ToDictionaryAsync(n => n.Id, cancellationToken);
        return all.Values
            .Where(n => n.IsDeleted && !n.NodeType.IsContainer() && !DeletedWithParent(n, all))
            .OrderByDescending(n => n.UpdatedUtc)
            .Select(n =>
            {
                var batch = DeleteBatch(n, all);
                return new DeletedItem(n.Id, n.NodeType, n.Title, batch.Count, batch.Sum(b => b.WordCount), n.UpdatedUtc);
            })
            .ToList();
    }

    /// <summary>
    /// Brings back a deleted item with everything deleted along with it, at the end of its old parent (or of the
    /// manuscript when the parent is gone). Returns the restored item's id.
    /// </summary>
    public async Task<Guid> RestoreDeletedAsync(Guid nodeId, CancellationToken cancellationToken = default)
    {
        var node = await db.ManuscriptNodes.IgnoreQueryFilters().FirstOrDefaultAsync(n => n.Id == nodeId && n.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("The deleted item doesn't exist.");
        await authorizer.EnsureAsync(node.ProjectId, ProjectPermission.Edit, cancellationToken);

        var all = await db.ManuscriptNodes.IgnoreQueryFilters().Where(n => n.ProjectId == node.ProjectId)
            .ToDictionaryAsync(n => n.Id, cancellationToken);
        var batch = DeleteBatch(all[nodeId], all);
        var ids = batch.Select(n => n.Id).ToList();
        var from = node.UpdatedUtc - DeleteBatchWindow;
        var to = node.UpdatedUtc + DeleteBatchWindow;
        var contents = await db.ManuscriptContents.IgnoreQueryFilters()
            .Where(c => ids.Contains(c.NodeId) && c.IsDeleted && c.UpdatedUtc >= from && c.UpdatedUtc <= to)
            .ToListAsync(cancellationToken);
        foreach (var item in batch)
        {
            item.IsDeleted = false;
        }

        foreach (var content in contents.GroupBy(c => c.NodeId).Select(g => g.OrderByDescending(c => c.UpdatedUtc).First()))
        {
            content.IsDeleted = false;
        }

        var live = all.Values.Where(n => !n.IsDeleted).ToDictionary(n => n.Id);
        PlaceAtEnd(live[nodeId], live);
        await db.SaveChangesAsync(cancellationToken);
        var texts = contents.Where(c => !c.IsDeleted).ToDictionary(c => c.NodeId, c => c.PlainText);
        searchIndex.UpsertMany(batch.Select(n => SearchDocuments.ForNode(n, texts.GetValueOrDefault(n.Id))));
        return nodeId;
    }

    // ---------------------------------------------------------------- new projects

    /// <summary>The structure every new project starts with: a title page, Chapter 1 with Scene 1, and an About the Author page.</summary>
    public static IReadOnlyList<ManuscriptNode> CreateDefaultStructure(Guid projectId)
    {
        var (front, body, back) = CreateSections(projectId);
        var chapter = new ManuscriptNode { Id = NewId(), ProjectId = projectId, ParentId = body.Id, NodeType = ManuscriptNodeType.Chapter, Title = "Chapter 1" };
        return
        [
            front, body, back,
            new ManuscriptNode { Id = NewId(), ProjectId = projectId, ParentId = front.Id, NodeType = ManuscriptNodeType.Page, Title = "Title Page" },
            chapter,
            new ManuscriptNode { Id = NewId(), ProjectId = projectId, ParentId = chapter.Id, NodeType = ManuscriptNodeType.Scene, Title = "Scene 1" },
            new ManuscriptNode { Id = NewId(), ProjectId = projectId, ParentId = back.Id, NodeType = ManuscriptNodeType.Page, Title = "About the Author" },
        ];
    }

    // ---------------------------------------------------------------- internals

    private sealed record FlatNode(Guid Id, Guid? ParentId, ManuscriptNodeType NodeType, string Title, int SortOrder, NodeStatus Status, bool HasSummary, bool IsFavorite, int WordCount);

    private static ManuscriptTree BuildTree(List<FlatNode> rows)
    {
        var byParent = rows.Where(r => r.ParentId is not null).GroupBy(r => r.ParentId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.SortOrder).ThenBy(r => r.Title).ToList());
        var result = new List<NodeSummary>(rows.Count);
        void Visit(FlatNode row, int depth)
        {
            result.Add(new NodeSummary(row.Id, row.ParentId, row.NodeType, row.Title, row.SortOrder, depth, row.Status, row.HasSummary, row.IsFavorite, row.WordCount));
            foreach (var child in byParent.GetValueOrDefault(row.Id) ?? [])
            {
                Visit(child, depth + 1);
            }
        }

        foreach (var section in SectionOrder)
        {
            if (rows.FirstOrDefault(r => r.ParentId is null && r.NodeType == section) is { } root)
            {
                Visit(root, 0);
            }
        }

        return new ManuscriptTree(result);
    }

    /// <summary>Projects created before the manuscript existed get their three sections on first use.</summary>
    private async Task EnsureStructureAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var existing = await db.ManuscriptNodes.Where(n => n.ProjectId == projectId && n.ParentId == null)
            .Select(n => n.NodeType).ToListAsync(cancellationToken);
        if (SectionOrder.All(existing.Contains))
        {
            return;
        }

        var (front, body, back) = CreateSections(projectId);
        foreach (var section in new[] { front, body, back }.Where(s => !existing.Contains(s.NodeType)))
        {
            db.ManuscriptNodes.Add(section);
        }

        await SaveStructureAsync(cancellationToken);
    }

    private static (ManuscriptNode Front, ManuscriptNode Body, ManuscriptNode Back) CreateSections(Guid projectId) =>
    (
        new ManuscriptNode { Id = NewId(), ProjectId = projectId, NodeType = ManuscriptNodeType.FrontMatter, Title = "Front Matter", SortOrder = 0 },
        new ManuscriptNode { Id = NewId(), ProjectId = projectId, NodeType = ManuscriptNodeType.Body, Title = "Manuscript", SortOrder = 1 },
        new ManuscriptNode { Id = NewId(), ProjectId = projectId, NodeType = ManuscriptNodeType.BackMatter, Title = "Back Matter", SortOrder = 2 }
    );

    private async Task<ManuscriptNode> LoadNodeAsync(Guid nodeId, ProjectPermission permission, bool tracked, CancellationToken cancellationToken)
    {
        var query = tracked ? db.ManuscriptNodes : db.ManuscriptNodes.AsNoTracking();
        var node = await query.FirstOrDefaultAsync(n => n.Id == nodeId, cancellationToken)
            ?? throw new NotFoundException("The manuscript item doesn't exist.");
        await authorizer.EnsureAsync(node.ProjectId, permission, cancellationToken);
        return node;
    }

    private async Task<Dictionary<Guid, ManuscriptNode>> LoadProjectNodesAsync(Guid projectId, CancellationToken cancellationToken) =>
        await db.ManuscriptNodes.Where(n => n.ProjectId == projectId).ToDictionaryAsync(n => n.Id, cancellationToken);

    private Task<ManuscriptContent?> FindContentAsync(ManuscriptNode node, CancellationToken cancellationToken) =>
        db.ManuscriptContents.FirstOrDefaultAsync(c => c.NodeId == node.Id, cancellationToken);

    private void ApplyContent(ManuscriptNode node, ContentUpdate update, ManuscriptContent? content)
    {
        if (node.NodeType.IsContainer())
        {
            throw new AppValidationException("Sections don't hold text.");
        }

        ValidateDocument(update);
        if (content is null)
        {
            content = new ManuscriptContent { NodeId = node.Id, ProjectId = node.ProjectId };
            db.ManuscriptContents.Add(content);
        }

        content.ContentJson = update.ContentJson;
        content.PlainText = update.PlainText ?? "";
        node.WordCount = WordCounter.Words(content.PlainText);
        node.CharacterCount = WordCounter.Characters(content.PlainText);
        node.UpdatedUtc = DateTimeOffset.UtcNow;
    }

    internal static void ValidateDocument(ContentUpdate update)
    {
        if (update.ContentJson.Length > MaxContentLength || (update.PlainText?.Length ?? 0) > MaxContentLength)
        {
            throw new AppValidationException("This document is too large to save. Split it into smaller documents.");
        }

        if (update.ContentJson.Length == 0)
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(update.ContentJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("type", out var type) || type.GetString() != "doc")
            {
                throw new AppValidationException("The document content isn't in the expected format.");
            }
        }
        catch (JsonException)
        {
            throw new AppValidationException("The document content isn't valid.");
        }
    }

    /// <summary>Appends the blocks of the second editor document to the first.</summary>
    internal static string MergeDocuments(string? first, string? second)
    {
        static JsonArray Blocks(string? json)
        {
            if (string.IsNullOrEmpty(json) || JsonNode.Parse(json) is not JsonObject doc || doc["content"] is not JsonArray content)
            {
                return [];
            }

            return (JsonArray)content.DeepClone();
        }

        var blocks = Blocks(first);
        foreach (var block in Blocks(second))
        {
            blocks.Add(block!.DeepClone());
        }

        return new JsonObject { ["type"] = "doc", ["content"] = blocks }.ToJsonString();
    }

    private static void ValidateSubtree(ManuscriptNode node, List<ManuscriptNodeType> ancestors, Dictionary<Guid, ManuscriptNode> nodes)
    {
        if (ManuscriptRules.Check(node.NodeType, ancestors) is { } problem)
        {
            throw new AppValidationException(problem);
        }

        var childAncestors = new List<ManuscriptNodeType>(ancestors.Count + 1) { node.NodeType };
        childAncestors.AddRange(ancestors);
        foreach (var child in Children(node.Id, nodes))
        {
            ValidateSubtree(child, childAncestors, nodes);
        }
    }

    /// <summary>Types from the node up to its section (nearest first).</summary>
    private static List<ManuscriptNodeType> Ancestors(ManuscriptNode node, Dictionary<Guid, ManuscriptNode> nodes, bool includeSelf)
    {
        var chain = new List<ManuscriptNodeType>();
        for (var current = includeSelf ? node : node.ParentId is { } p ? nodes.GetValueOrDefault(p) : null;
             current is not null;
             current = current.ParentId is { } parentId ? nodes.GetValueOrDefault(parentId) : null)
        {
            chain.Add(current.NodeType);
        }

        return chain;
    }

    private static bool IsAncestor(Guid candidateId, ManuscriptNode node, Dictionary<Guid, ManuscriptNode> nodes)
    {
        for (var current = node; current is not null; current = current.ParentId is { } p ? nodes.GetValueOrDefault(p) : null)
        {
            if (current.Id == candidateId)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Saves a change to the tree's shape; a collision with a change made elsewhere at the same moment is reported plainly.</summary>
    private async Task SaveStructureAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConcurrencyException("The manuscript was changed somewhere else at the same moment. Try again.");
        }
    }

    /// <summary>The visible children in order; stashed items keep their parent but aren't counted among its children.</summary>
    private static List<ManuscriptNode> Children(Guid parentId, Dictionary<Guid, ManuscriptNode> nodes) =>
        nodes.Values.Where(n => n.ParentId == parentId && !n.IsStashed).OrderBy(n => n.SortOrder).ThenBy(n => n.Title).ToList();

    /// <summary>
    /// Appends a node returning to the manuscript (from the Stash or the deleted items) to its old parent, or to the
    /// first section that accepts it when the old parent is gone, hidden or no longer allowed. Returns the parent.
    /// </summary>
    private static Guid PlaceAtEnd(ManuscriptNode node, Dictionary<Guid, ManuscriptNode> nodes)
    {
        bool Fits(ManuscriptNode parent)
        {
            for (var current = parent; current is not null; current = current.ParentId is { } p ? nodes.GetValueOrDefault(p) : null)
            {
                if (current.IsStashed)
                {
                    return false;
                }

                if (current.ParentId is { } pid && !nodes.ContainsKey(pid))
                {
                    return false; // part of a deleted branch
                }
            }

            try
            {
                ValidateSubtree(node, Ancestors(parent, nodes, includeSelf: true), nodes);
                return true;
            }
            catch (AppValidationException)
            {
                return false;
            }
        }

        var candidates = new List<ManuscriptNode>();
        if (node.ParentId is { } old && nodes.GetValueOrDefault(old) is { } oldParent)
        {
            candidates.Add(oldParent);
        }

        candidates.AddRange(SectionOrder
            .OrderBy(s => s == ManuscriptNodeType.Body ? 0 : 1)
            .Select(s => nodes.Values.FirstOrDefault(n => n.ParentId == null && n.NodeType == s))
            .OfType<ManuscriptNode>());
        var target = candidates.FirstOrDefault(Fits)
            ?? throw new AppValidationException("There's nowhere in the manuscript this item can go.");

        var siblings = Children(target.Id, nodes).Where(n => n.Id != node.Id).ToList();
        siblings.Add(node);
        node.ParentId = target.Id;
        Renumber(siblings);
        return target.Id;
    }

    private static bool DeletedWithParent(ManuscriptNode node, Dictionary<Guid, ManuscriptNode> all) =>
        node.ParentId is { } p && all.GetValueOrDefault(p) is { IsDeleted: true } parent
        && (parent.UpdatedUtc - node.UpdatedUtc).Duration() <= DeleteBatchWindow;

    /// <summary>A deleted node and the descendants that were deleted with it.</summary>
    private static List<ManuscriptNode> DeleteBatch(ManuscriptNode root, Dictionary<Guid, ManuscriptNode> all)
    {
        var batch = new List<ManuscriptNode> { root };
        for (var i = 0; i < batch.Count; i++)
        {
            var id = batch[i].Id;
            batch.AddRange(all.Values.Where(n => n.ParentId == id && n.IsDeleted && (n.UpdatedUtc - root.UpdatedUtc).Duration() <= DeleteBatchWindow));
        }

        return batch;
    }

    /// <summary>Updates the search index after a title or summary change.</summary>
    private async Task ReindexAsync(IReadOnlyCollection<ManuscriptNode> nodes, CancellationToken cancellationToken)
    {
        var ids = nodes.Where(n => !n.NodeType.IsContainer()).Select(n => n.Id).ToList();
        if (ids.Count == 0)
        {
            return;
        }

        var texts = await db.ManuscriptContents.AsNoTracking().Where(c => ids.Contains(c.NodeId))
            .ToDictionaryAsync(c => c.NodeId, c => c.PlainText, cancellationToken);
        searchIndex.UpsertMany(nodes.Where(n => ids.Contains(n.Id)).Select(n => SearchDocuments.ForNode(n, texts.GetValueOrDefault(n.Id))));
    }

    private static IEnumerable<ManuscriptNode> Descendants(ManuscriptNode node, Dictionary<Guid, ManuscriptNode> nodes) =>
        Children(node.Id, nodes).SelectMany(child => Descendants(child, nodes).Prepend(child));

    private static void Renumber(List<ManuscriptNode> ordered)
    {
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].SortOrder = i;
        }
    }

    private static string DefaultTitle(ManuscriptNodeType type, ManuscriptNode parent, Dictionary<Guid, ManuscriptNode> nodes) => type switch
    {
        ManuscriptNodeType.Part => $"Part {nodes.Values.Count(n => n.NodeType == ManuscriptNodeType.Part) + 1}",
        ManuscriptNodeType.Chapter => $"Chapter {nodes.Values.Count(n => n.NodeType == ManuscriptNodeType.Chapter) + 1}",
        ManuscriptNodeType.Scene => $"Scene {Children(parent.Id, nodes).Count(n => n.NodeType == ManuscriptNodeType.Scene) + 1}",
        ManuscriptNodeType.Folder => "New Folder",
        _ => "Untitled Page",
    };

    private static string Clean(string value, int maxLength)
    {
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    internal static Guid NewId() => IdGenerator.Next(null!);

    private static NodeDetails ToDetails(ManuscriptNode node) =>
        new(node.Id, node.ProjectId, node.ParentId, node.NodeType, node.Title, node.Status, node.Summary, node.IsFavorite,
            node.WordCount, node.CharacterCount, node.UpdatedUtc);

    private static void Validate(NodeDetailsInput input)
    {
        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(input, new ValidationContext(input), results, validateAllProperties: true)
            || string.IsNullOrWhiteSpace(input.Title))
        {
            throw new AppValidationException(results.FirstOrDefault()?.ErrorMessage ?? "A title is required.");
        }
    }
}
