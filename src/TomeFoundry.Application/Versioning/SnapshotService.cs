using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Authorization;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Domain;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Versioning;

namespace TomeFoundry.Application.Versioning;

/// <summary>
/// Revision history for manuscript documents (catalog 10.8–10.10, 16.2–16.4): snapshots the writer takes, automatic
/// ones taken before each editing session and before a restore, and restoring any of them.
/// </summary>
public sealed class SnapshotService(IAppDbContext db, IProjectAuthorizer authorizer, ManuscriptService manuscript)
{
    /// <summary>The document's snapshots, newest first.</summary>
    public async Task<IReadOnlyList<SnapshotSummary>> ListAsync(Guid nodeId, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.View, cancellationToken);
        return await db.Snapshots.AsNoTracking()
            .Where(s => s.TargetType == ContentTarget.Manuscript && s.TargetId == node.Id)
            .OrderByDescending(s => s.CreatedUtc)
            .Select(s => new SnapshotSummary(s.Id, s.TargetType, s.TargetId, s.Label, s.IsAutomatic, s.WordCount, s.CreatedUtc))
            .ToListAsync(cancellationToken);
    }

    public async Task<SnapshotDetails> GetAsync(Guid snapshotId, CancellationToken cancellationToken = default)
    {
        var snapshot = await LoadAsync(snapshotId, ProjectPermission.View, cancellationToken);
        var content = ContentHistory.Unpack(snapshot.Content);
        return new SnapshotDetails(snapshot.Id, snapshot.TargetType, snapshot.TargetId, snapshot.Label, snapshot.IsAutomatic,
            snapshot.WordCount, snapshot.CreatedUtc, content.ContentJson, content.PlainText);
    }

    /// <summary>Keeps the document's current text under a label (catalog 10.10, 16.4).</summary>
    public async Task<Guid> TakeAsync(Guid nodeId, string? label = null, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.Edit, cancellationToken);
        var content = await CurrentAsync(node.Id, cancellationToken);
        if (content is null || content.ContentJson.Length == 0)
        {
            throw new AppValidationException("There's no text to keep yet.");
        }

        var snapshot = ContentHistory.Add(db, ContentTarget.Manuscript, node.Id, node.ProjectId, content, Label(label), automatic: false);
        await db.SaveChangesAsync(cancellationToken);
        return snapshot.Id;
    }

    /// <summary>
    /// Snapshots every document in an item and beneath it (a chapter, a part, the whole manuscript) under one label,
    /// for example before a big revision. Returns how many documents were kept.
    /// </summary>
    public async Task<int> TakeAllAsync(Guid nodeId, string? label = null, CancellationToken cancellationToken = default)
    {
        var node = await LoadNodeAsync(nodeId, ProjectPermission.Edit, cancellationToken);
        var tree = await manuscript.GetTreeAsync(node.ProjectId, cancellationToken);
        var ids = tree.Subtree(nodeId).Where(n => !n.NodeType.IsContainer()).Select(n => n.Id).ToList();
        var contents = await db.ManuscriptContents.AsNoTracking()
            .Where(c => ids.Contains(c.NodeId) && c.ContentJson != "")
            .Select(c => new { c.NodeId, c.ContentJson, c.PlainText })
            .ToListAsync(cancellationToken);
        var text = Label(label);
        foreach (var content in contents)
        {
            ContentHistory.Add(db, ContentTarget.Manuscript, content.NodeId, node.ProjectId, new ContentUpdate(content.ContentJson, content.PlainText), text, automatic: false);
        }

        await db.SaveChangesAsync(cancellationToken);
        return contents.Count;
    }

    /// <summary>
    /// Puts a snapshot's text back into the document (catalog 10.9, 16.3). The text it replaces is kept as an
    /// automatic snapshot first, so a restore can itself be undone.
    /// </summary>
    public async Task<SaveResult> RestoreAsync(Guid snapshotId, CancellationToken cancellationToken = default)
    {
        var snapshot = await LoadAsync(snapshotId, ProjectPermission.Edit, cancellationToken);
        if (snapshot.TargetType != ContentTarget.Manuscript)
        {
            throw new AppValidationException("Only manuscript snapshots can be restored.");
        }

        var node = await LoadNodeAsync(snapshot.TargetId, ProjectPermission.Edit, cancellationToken);
        if (await CurrentAsync(node.Id, cancellationToken) is { ContentJson.Length: > 0 } current)
        {
            await ContentHistory.PruneAsync(db, ContentTarget.Manuscript, node.Id, cancellationToken);
            ContentHistory.Add(db, ContentTarget.Manuscript, node.Id, node.ProjectId, current, $"Before restoring “{snapshot.Label}”", automatic: true);
            await db.SaveChangesAsync(cancellationToken);
        }

        return await manuscript.ReplaceContentAsync(node.Id, ContentHistory.Unpack(snapshot.Content), cancellationToken);
    }

    public async Task RenameAsync(Guid snapshotId, string label, CancellationToken cancellationToken = default)
    {
        var snapshot = await LoadAsync(snapshotId, ProjectPermission.Edit, cancellationToken);
        snapshot.Label = Label(label);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(Guid snapshotId, CancellationToken cancellationToken = default)
    {
        var snapshot = await LoadAsync(snapshotId, ProjectPermission.Edit, cancellationToken);
        snapshot.Content = [];
        db.Snapshots.Remove(snapshot);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<ContentUpdate?> CurrentAsync(Guid nodeId, CancellationToken cancellationToken) =>
        await db.ManuscriptContents.AsNoTracking().Where(c => c.NodeId == nodeId)
            .Select(c => new ContentUpdate(c.ContentJson, c.PlainText)).FirstOrDefaultAsync(cancellationToken);

    private async Task<Snapshot> LoadAsync(Guid snapshotId, ProjectPermission permission, CancellationToken cancellationToken)
    {
        var snapshot = await db.Snapshots.FirstOrDefaultAsync(s => s.Id == snapshotId, cancellationToken)
            ?? throw new NotFoundException("The snapshot doesn't exist.");
        await authorizer.EnsureAsync(snapshot.ProjectId, permission, cancellationToken);
        return snapshot;
    }

    /// <summary>Snapshots of stashed items stay available, so this doesn't go through the tree.</summary>
    private async Task<ManuscriptNode> LoadNodeAsync(Guid nodeId, ProjectPermission permission, CancellationToken cancellationToken)
    {
        var node = await db.ManuscriptNodes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == nodeId, cancellationToken)
            ?? throw new NotFoundException("The manuscript item doesn't exist.");
        await authorizer.EnsureAsync(node.ProjectId, permission, cancellationToken);
        return node;
    }

    private static string Label(string? label) =>
        string.IsNullOrWhiteSpace(label) ? $"Snapshot {DateTime.Now:g}" : label.Trim().Length <= 200 ? label.Trim() : label.Trim()[..200];
}
