using System.IO.Compression;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Domain;
using TomeFoundry.Domain.Versioning;

namespace TomeFoundry.Application.Versioning;

/// <summary>
/// Writes snapshots. Shared by <see cref="SnapshotService"/> (manual snapshots, restores) and the autosave path, which
/// keeps the text as it was before each editing session (catalog 10.10, 16.4).
/// </summary>
internal static class ContentHistory
{
    /// <summary>Saves made within this long of the newest snapshot don't take another automatic one.</summary>
    public static readonly TimeSpan AutomaticInterval = TimeSpan.FromHours(1);

    /// <summary>Automatic snapshots kept per document; older ones are dropped. Manual snapshots are always kept.</summary>
    public const int MaxAutomatic = 25;

    /// <summary>
    /// Before an autosave overwrites <paramref name="current"/>, keeps it as an automatic snapshot when the document
    /// has no snapshot from the last hour. Empty documents aren't worth keeping.
    /// </summary>
    public static async Task CaptureBeforeEditAsync(
        IAppDbContext db, ContentTarget target, Guid targetId, Guid projectId, ContentUpdate current, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(current.PlainText))
        {
            return;
        }

        var since = now - AutomaticInterval;
        if (await db.Snapshots.AnyAsync(s => s.TargetType == target && s.TargetId == targetId && s.CreatedUtc >= since, cancellationToken))
        {
            return;
        }

        await PruneAsync(db, target, targetId, cancellationToken);
        Add(db, target, targetId, projectId, current, "Before editing", automatic: true);
    }

    public static Snapshot Add(IAppDbContext db, ContentTarget target, Guid targetId, Guid projectId, ContentUpdate content, string label, bool automatic)
    {
        var snapshot = new Snapshot
        {
            Id = ManuscriptService.NewId(),
            ProjectId = projectId,
            TargetType = target,
            TargetId = targetId,
            Label = label.Length <= 200 ? label : label[..200],
            IsAutomatic = automatic,
            WordCount = WordCounter.Words(content.PlainText),
            Content = Pack(content),
        };
        db.Snapshots.Add(snapshot);
        return snapshot;
    }

    /// <summary>Makes room for one more automatic snapshot by dropping the oldest beyond <see cref="MaxAutomatic"/>.</summary>
    public static async Task PruneAsync(IAppDbContext db, ContentTarget target, Guid targetId, CancellationToken cancellationToken)
    {
        var old = await db.Snapshots
            .Where(s => s.TargetType == target && s.TargetId == targetId && s.IsAutomatic)
            .OrderByDescending(s => s.CreatedUtc)
            .Skip(MaxAutomatic - 1)
            .ToListAsync(cancellationToken);
        foreach (var snapshot in old)
        {
            // Rows are soft-deleted like everything else; clearing the content keeps the history table small.
            snapshot.Content = [];
            db.Snapshots.Remove(snapshot);
        }
    }

    /// <summary>GZip, the format of SQL Server's COMPRESS(), so DECOMPRESS(Content) works in T-SQL too.</summary>
    public static byte[] Pack(ContentUpdate content)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            JsonSerializer.Serialize(gzip, new Payload(content.ContentJson, content.PlainText ?? ""));
        }

        return buffer.ToArray();
    }

    public static ContentUpdate Unpack(byte[] data)
    {
        using var gzip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
        var payload = JsonSerializer.Deserialize<Payload>(gzip) ?? new Payload("", "");
        return new ContentUpdate(payload.Json, payload.Text);
    }

    private sealed record Payload(string Json, string Text);
}
