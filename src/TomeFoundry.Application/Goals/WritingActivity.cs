using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Domain.Goals;

namespace TomeFoundry.Application.Goals;

/// <summary>
/// Records words written per writing session (catalog 11.9, 11.16). Called by every manuscript autosave: the change
/// in the document's word count goes to the writer's current session, which ends after <see cref="SessionGap"/> without saves.
/// </summary>
public sealed class WritingActivity(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    public static readonly TimeSpan SessionGap = TimeSpan.FromMinutes(30);

    /// <summary>The writer's calendar day, in the server's time zone (the PC's own on desktop; set TZ for Docker).</summary>
    public DateOnly Today => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);

    public DateTimeOffset Now => clock.GetUtcNow();

    /// <summary>Adds a word-count change to the current session. Doesn't save; the caller's SaveChanges does.</summary>
    internal async Task TrackAsync(Guid projectId, int wordsBefore, int wordsAfter, CancellationToken cancellationToken)
    {
        var delta = wordsAfter - wordsBefore;
        if (delta == 0)
        {
            return;
        }

        var session = await CurrentSessionAsync(projectId, tracked: true, cancellationToken);
        if (session is null)
        {
            session = new WritingSession { ProjectId = projectId, OwnerId = currentUser.UserId, Day = Today, StartedUtc = Now };
            db.WritingSessions.Add(session);
        }

        session.LastActivityUtc = Now;
        if (delta > 0)
        {
            session.WordsAdded += delta;
        }
        else
        {
            session.WordsRemoved -= delta;
        }
    }

    /// <summary>The writer's session in progress, or null after a pause of more than <see cref="SessionGap"/>.</summary>
    public Task<WritingSession?> CurrentSessionAsync(Guid projectId, bool tracked, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;
        var since = Now - SessionGap;
        var query = tracked ? db.WritingSessions : db.WritingSessions.AsNoTracking();
        return query
            .Where(s => s.ProjectId == projectId && s.OwnerId == userId && s.LastActivityUtc >= since)
            .OrderByDescending(s => s.LastActivityUtc)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
