using TomeFoundry.Domain.Manuscript;

namespace TomeFoundry.Application.Goals;

/// <summary>A project's word goals and deadline (catalog 11.1, 11.4, 11.6, 11.13). Empty means no goal.</summary>
public sealed class GoalsInput
{
    public int? WordGoal { get; set; }

    public int? DailyWordGoal { get; set; }

    public int? SessionWordGoal { get; set; }

    public DateOnly? Deadline { get; set; }
}

public sealed record DailyWords(DateOnly Day, int Words);

/// <summary>Overall manuscript metrics (catalog 11.10). Front and back matter aren't counted in the totals.</summary>
public sealed record ManuscriptStats(
    int Words,
    int Characters,
    int Parts,
    int Chapters,
    int Scenes,
    int AverageChapterWords,
    int AverageSceneWords,
    int FrontAndBackMatterWords,
    IReadOnlyDictionary<NodeStatus, int> StatusCounts)
{
    /// <summary>At a typical 250 words a minute.</summary>
    public int ReadingMinutes => (int)Math.Ceiling(Words / 250.0);

    /// <summary>Printed pages at roughly 300 words a page.</summary>
    public int Pages => (int)Math.Ceiling(Words / 300.0);
}

/// <summary>Everything the Writing Goals panel shows (catalog 11.1–11.16).</summary>
public sealed record GoalsOverview(
    int? WordGoal,
    int? DailyWordGoal,
    int? SessionWordGoal,
    DateOnly? Deadline,
    DateOnly Today,
    int TodayWords,
    int SessionWords,
    DateTimeOffset? SessionStartedUtc,
    int? DaysLeft,
    int? WordsPerDayNeeded,
    int Streak,
    IReadOnlyList<DailyWords> Recent,
    ManuscriptStats Stats)
{
    public int ManuscriptWords => Stats.Words;
}

/// <summary>A writing task (catalog 11.12, 11.13).</summary>
public sealed record TaskItem(Guid Id, string Title, bool IsDone, DateOnly? DueDate, Guid? NodeId, string? NodeTitle, bool IsOverdue);
