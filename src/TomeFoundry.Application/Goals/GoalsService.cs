using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Authorization;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Domain.Goals;
using TomeFoundry.Domain.Manuscript;

namespace TomeFoundry.Application.Goals;

/// <summary>
/// Writing goals, statistics and tasks (catalog 11.1, 11.4, 11.6, 11.7, 11.9, 11.10, 11.12, 11.13, 11.16).
/// Daily and session words are the current writer's own; the words come from <see cref="WritingActivity"/>.
/// </summary>
public sealed class GoalsService(IAppDbContext db, IProjectAuthorizer authorizer, ICurrentUser currentUser, ManuscriptService manuscript, WritingActivity activity)
{
    public const int MaxGoal = 10_000_000;

    /// <summary>Days shown in the recent-days chart, including today.</summary>
    public const int RecentDays = 14;

    // ---------------------------------------------------------------- goals and statistics

    public async Task<GoalsOverview> GetOverviewAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.View, cancellationToken);
        var goals = await db.Projects.AsNoTracking().Where(p => p.Id == projectId)
            .Select(p => new { p.WordGoal, p.DailyWordGoal, p.SessionWordGoal, p.Deadline })
            .FirstAsync(cancellationToken);
        var stats = await StatsAsync(projectId, cancellationToken);

        var today = activity.Today;
        var userId = currentUser.UserId;
        var since = today.AddDays(-365);
        var days = await db.WritingSessions.AsNoTracking()
            .Where(s => s.ProjectId == projectId && s.OwnerId == userId && s.Day >= since)
            .GroupBy(s => s.Day)
            .Select(g => new { Day = g.Key, Words = g.Sum(s => s.WordsAdded - s.WordsRemoved) })
            .ToDictionaryAsync(d => d.Day, d => d.Words, cancellationToken);
        var recent = Enumerable.Range(0, RecentDays)
            .Select(i => today.AddDays(i - RecentDays + 1))
            .Select(d => new DailyWords(d, days.GetValueOrDefault(d)))
            .ToList();

        // Consecutive days with words written, counting back from today (or yesterday, when today hasn't started yet).
        var streak = 0;
        for (var day = days.GetValueOrDefault(today) > 0 ? today : today.AddDays(-1); days.GetValueOrDefault(day) > 0; day = day.AddDays(-1))
        {
            streak++;
        }

        var session = await activity.CurrentSessionAsync(projectId, tracked: false, cancellationToken);
        int? daysLeft = goals.Deadline is { } deadline ? deadline.DayNumber - today.DayNumber : null;
        int? perDay = null;
        if (goals.WordGoal is { } target && daysLeft is { } left)
        {
            var remaining = Math.Max(0, target - stats.Words);
            // Today counts as a writing day, so a deadline of today leaves one day.
            perDay = remaining == 0 ? 0 : left < 0 ? null : (int)Math.Ceiling(remaining / (double)(left + 1));
        }

        return new GoalsOverview(
            goals.WordGoal, goals.DailyWordGoal, goals.SessionWordGoal, goals.Deadline, today,
            days.GetValueOrDefault(today), session?.NetWords ?? 0, session?.StartedUtc, daysLeft, perDay, streak, recent, stats);
    }

    public async Task SetGoalsAsync(Guid projectId, GoalsInput input, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.Edit, cancellationToken);
        var project = await db.Projects.FirstAsync(p => p.Id == projectId, cancellationToken);
        project.WordGoal = Goal(input.WordGoal, "The manuscript goal");
        project.DailyWordGoal = Goal(input.DailyWordGoal, "The daily goal");
        project.SessionWordGoal = Goal(input.SessionWordGoal, "The session goal");
        project.Deadline = input.Deadline;
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Totals over the manuscript body (catalog 11.10).</summary>
    public async Task<ManuscriptStats> StatsAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        var tree = await manuscript.GetTreeAsync(projectId, cancellationToken);
        var body = tree.Subtree(tree.Section(ManuscriptNodeType.Body).Id).ToList();
        var bodyIds = body.Select(n => n.Id).ToList();
        var characters = await db.ManuscriptNodes.AsNoTracking()
            .Where(n => n.ProjectId == projectId && bodyIds.Contains(n.Id))
            .SumAsync(n => n.CharacterCount, cancellationToken);
        var words = body.Sum(n => n.WordCount);
        var chapters = body.Where(n => n.NodeType == ManuscriptNodeType.Chapter).ToList();
        var scenes = body.Where(n => n.NodeType == ManuscriptNodeType.Scene).ToList();
        var allWords = tree.Nodes.Sum(n => n.WordCount);
        var statuses = body.Where(n => n.NodeType is ManuscriptNodeType.Chapter or ManuscriptNodeType.Scene)
            .GroupBy(n => n.Status)
            .ToDictionary(g => g.Key, g => g.Count());
        return new ManuscriptStats(
            words, characters,
            body.Count(n => n.NodeType == ManuscriptNodeType.Part),
            chapters.Count, scenes.Count,
            chapters.Count == 0 ? 0 : (int)Math.Round(chapters.Average(c => tree.TotalWords(c.Id))),
            scenes.Count == 0 ? 0 : (int)Math.Round(scenes.Average(s => s.WordCount)),
            allWords - words,
            statuses);
    }

    // ---------------------------------------------------------------- tasks (catalog 11.12, 11.13)

    /// <summary>Open tasks in their saved order, then finished tasks, most recently finished first.</summary>
    public async Task<IReadOnlyList<TaskItem>> ListTasksAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.View, cancellationToken);
        var today = activity.Today;
        var rows = await db.WritingTasks.AsNoTracking().Where(t => t.ProjectId == projectId).ToListAsync(cancellationToken);
        var nodeIds = rows.Where(t => t.NodeId != null).Select(t => t.NodeId!.Value).Distinct().ToList();
        var titles = await db.ManuscriptNodes.AsNoTracking().Where(n => nodeIds.Contains(n.Id))
            .ToDictionaryAsync(n => n.Id, n => n.Title, cancellationToken);
        return rows
            .OrderBy(t => t.IsDone)
            .ThenBy(t => t.IsDone ? 0 : t.SortOrder)
            .ThenByDescending(t => t.IsDone ? t.UpdatedUtc : default)
            .Select(t => new TaskItem(t.Id, t.Title, t.IsDone, t.DueDate, t.NodeId is { } n && titles.ContainsKey(n) ? n : null,
                t.NodeId is { } id ? titles.GetValueOrDefault(id) : null, !t.IsDone && t.DueDate < today))
            .ToList();
    }

    public async Task<Guid> AddTaskAsync(Guid projectId, string title, DateOnly? dueDate = null, Guid? nodeId = null, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.Edit, cancellationToken);
        await EnsureNodeAsync(projectId, nodeId, cancellationToken);
        var task = new WritingTask
        {
            Id = ManuscriptService.NewId(),
            ProjectId = projectId,
            Title = TaskTitle(title),
            DueDate = dueDate,
            NodeId = nodeId,
            SortOrder = await db.WritingTasks.CountAsync(t => t.ProjectId == projectId && !t.IsDone, cancellationToken),
        };
        db.WritingTasks.Add(task);
        await db.SaveChangesAsync(cancellationToken);
        return task.Id;
    }

    public async Task UpdateTaskAsync(Guid id, string title, DateOnly? dueDate, Guid? nodeId, CancellationToken cancellationToken = default)
    {
        var task = await LoadTaskAsync(id, cancellationToken);
        await EnsureNodeAsync(task.ProjectId, nodeId, cancellationToken);
        task.Title = TaskTitle(title);
        task.DueDate = dueDate;
        task.NodeId = nodeId;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetTaskDoneAsync(Guid id, bool done, CancellationToken cancellationToken = default)
    {
        var task = await LoadTaskAsync(id, cancellationToken);
        if (task.IsDone == done)
        {
            return;
        }

        task.IsDone = done;
        if (!done)
        {
            task.SortOrder = await db.WritingTasks.CountAsync(t => t.ProjectId == task.ProjectId && !t.IsDone, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Moves an open task to a new position among the open tasks.</summary>
    public async Task MoveTaskAsync(Guid id, int index, CancellationToken cancellationToken = default)
    {
        var task = await LoadTaskAsync(id, cancellationToken);
        var open = await db.WritingTasks.Where(t => t.ProjectId == task.ProjectId && !t.IsDone && t.Id != id)
            .OrderBy(t => t.SortOrder).ToListAsync(cancellationToken);
        open.Insert(Math.Clamp(index, 0, open.Count), task);
        for (var i = 0; i < open.Count; i++)
        {
            open[i].SortOrder = i;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteTaskAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var task = await LoadTaskAsync(id, cancellationToken);
        db.WritingTasks.Remove(task);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<WritingTask> LoadTaskAsync(Guid id, CancellationToken cancellationToken)
    {
        var task = await db.WritingTasks.FirstOrDefaultAsync(t => t.Id == id, cancellationToken)
            ?? throw new NotFoundException("The task doesn't exist.");
        await authorizer.EnsureAsync(task.ProjectId, ProjectPermission.Edit, cancellationToken);
        return task;
    }

    private async Task EnsureNodeAsync(Guid projectId, Guid? nodeId, CancellationToken cancellationToken)
    {
        if (nodeId is { } id && !await db.ManuscriptNodes.AnyAsync(n => n.Id == id && n.ProjectId == projectId, cancellationToken))
        {
            throw new NotFoundException("The manuscript item doesn't exist.");
        }
    }

    private static string TaskTitle(string? title)
    {
        var text = title?.Trim() ?? "";
        if (text.Length == 0)
        {
            throw new AppValidationException("Describe the task.");
        }

        return text.Length <= 300 ? text : text[..300];
    }

    private static int? Goal(int? value, string what) => value switch
    {
        null or 0 => null,
        < 0 or > MaxGoal => throw new AppValidationException($"{what} must be between 1 and {MaxGoal:N0} words."),
        _ => value,
    };
}
