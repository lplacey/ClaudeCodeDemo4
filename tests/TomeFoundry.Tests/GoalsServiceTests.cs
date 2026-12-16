using TomeFoundry.Application;
using TomeFoundry.Application.Goals;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Projects;

namespace TomeFoundry.Tests;

/// <summary>Goals, session and daily statistics, and tasks (catalog section 11), against LocalDB with a test clock.</summary>
public sealed class GoalsServiceTests : ServiceTestBase, IClassFixture<LocalDbFixture>
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly TestClock clock;

    public GoalsServiceTests(LocalDbFixture database) : this(database, new TestClock(Start))
    {
    }

    private GoalsServiceTests(LocalDbFixture database, TestClock clock) : base(database, clock) => this.clock = clock;

    private static ContentUpdate Words(int count) => Content(string.Join(' ', Enumerable.Repeat("word", count)));

    private async Task<(Guid Project, Guid Scene)> NewSceneAsync()
    {
        var project = await NewProjectAsync();
        return (project, (await TreeAsync(project)).Nodes.First(n => n.NodeType == ManuscriptNodeType.Scene).Id);
    }

    private Task<GoalsOverview> OverviewAsync(Guid project, Guid? asUser = null) => Run<GoalsService, GoalsOverview>(s => s.GetOverviewAsync(project), asUser);

    [Fact]
    public async Task SavesAddUpIntoSessionsAndDays()
    {
        var (project, scene) = await NewSceneAsync();
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Words(100)));
        clock.Advance(TimeSpan.FromMinutes(10));
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Words(250)));
        clock.Advance(TimeSpan.FromMinutes(5));
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Words(230))); // deleting counts against the session

        var overview = await OverviewAsync(project);
        Assert.Equal((230, 230, 230), (overview.SessionWords, overview.TodayWords, overview.ManuscriptWords));
        Assert.Equal(Start, overview.SessionStartedUtc);

        // After a pause the next save starts a new session; the day keeps counting.
        clock.Advance(TimeSpan.FromMinutes(45));
        Assert.Equal(0, (await OverviewAsync(project)).SessionWords);
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Words(300)));
        overview = await OverviewAsync(project);
        Assert.Equal((70, 300), (overview.SessionWords, overview.TodayWords));

        // The next day.
        clock.Advance(TimeSpan.FromDays(1));
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Words(350)));
        overview = await OverviewAsync(project);
        Assert.Equal(GoalsService.RecentDays, overview.Recent.Count);
        Assert.Equal([300, 50], overview.Recent.TakeLast(2).Select(d => d.Words));
        Assert.Equal(new DateOnly(2026, 12, 2), overview.Today);
        Assert.Equal(2, overview.Streak);
    }

    [Fact]
    public async Task EachWriterHasTheirOwnStatisticsAndRestoresDontCount()
    {
        var (project, scene) = await NewSceneAsync();
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Words(40)));
        var editor = await AddMemberAsync(project, ProjectRole.Editor);
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Words(50)), editor);

        Assert.Equal(40, (await OverviewAsync(project)).TodayWords);
        Assert.Equal(10, (await OverviewAsync(project, editor)).TodayWords);

        var snapshot = await Run<TomeFoundry.Application.Versioning.SnapshotService, Guid>(s => s.TakeAsync(scene));
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Words(5)));
        await Run<TomeFoundry.Application.Versioning.SnapshotService, SaveResult>(s => s.RestoreAsync(snapshot));
        Assert.Equal(40 - 45, (await OverviewAsync(project)).TodayWords);
    }

    [Fact]
    public async Task GoalsDeadlinesAndWordsPerDay()
    {
        var (project, scene) = await NewSceneAsync();
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Words(1000)));
        await Run<GoalsService>(s => s.SetGoalsAsync(project, new GoalsInput
        {
            WordGoal = 10_000, DailyWordGoal = 500, SessionWordGoal = 250, Deadline = new DateOnly(2026, 12, 10),
        }));

        var overview = await OverviewAsync(project);
        Assert.Equal((10_000, 500, 250), (overview.WordGoal, overview.DailyWordGoal, overview.SessionWordGoal));
        Assert.Equal(9, overview.DaysLeft);
        Assert.Equal(900, overview.WordsPerDayNeeded); // 9,000 words over the 10 days including today

        await Run<GoalsService>(s => s.SetGoalsAsync(project, new GoalsInput { WordGoal = 0 }));
        overview = await OverviewAsync(project);
        Assert.Null(overview.WordGoal);
        Assert.Null(overview.WordsPerDayNeeded);

        await Assert.ThrowsAsync<AppValidationException>(() => Run<GoalsService>(s => s.SetGoalsAsync(project, new GoalsInput { DailyWordGoal = -5 })));
        var viewer = await AddMemberAsync(project, ProjectRole.Viewer);
        await Assert.ThrowsAsync<ForbiddenException>(() => Run<GoalsService>(s => s.SetGoalsAsync(project, new GoalsInput()), viewer));
    }

    [Fact]
    public async Task ManuscriptStatisticsCountTheBodyOnly()
    {
        var project = await NewProjectAsync();
        var tree = await TreeAsync(project);
        var chapter = tree.Nodes.First(n => n.NodeType == ManuscriptNodeType.Chapter).Id;
        var scene1 = tree.Nodes.First(n => n.NodeType == ManuscriptNodeType.Scene).Id;
        var scene2 = await Run<ManuscriptService, Guid>(s => s.CreateAsync(project, ManuscriptNodeType.Scene, chapter));
        var titlePage = tree.Nodes.First(n => n.NodeType == ManuscriptNodeType.Page).Id;
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene1, Words(300)));
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene2, Words(100)));
        await Run<ManuscriptService>(s => s.SaveContentAsync(titlePage, Words(7)));
        await Run<ManuscriptService>(s => s.SetStatusAsync(scene1, NodeStatus.Drafted));

        var stats = await Run<GoalsService, ManuscriptStats>(s => s.StatsAsync(project));
        Assert.Equal((400, 1, 2, 400, 200, 7), (stats.Words, stats.Chapters, stats.Scenes, stats.AverageChapterWords, stats.AverageSceneWords, stats.FrontAndBackMatterWords));
        Assert.Equal(1, stats.StatusCounts[NodeStatus.Drafted]);
        Assert.Equal((2, 2), (stats.ReadingMinutes, stats.Pages));
    }

    [Fact]
    public async Task TasksCanBeAddedOrderedFinishedAndDeleted()
    {
        var (project, scene) = await NewSceneAsync();
        var a = await Run<GoalsService, Guid>(s => s.AddTaskAsync(project, "Outline act two"));
        var b = await Run<GoalsService, Guid>(s => s.AddTaskAsync(project, "Fix the opening", new DateOnly(2026, 11, 30), scene));
        var c = await Run<GoalsService, Guid>(s => s.AddTaskAsync(project, "Send to editor", new DateOnly(2026, 12, 20)));
        await Run<GoalsService>(s => s.MoveTaskAsync(c, 0));
        await Run<GoalsService>(s => s.SetTaskDoneAsync(a, true));

        var tasks = await Run<GoalsService, IReadOnlyList<TaskItem>>(s => s.ListTasksAsync(project));
        Assert.Equal(["Send to editor", "Fix the opening", "Outline act two"], tasks.Select(t => t.Title));
        Assert.Equal((true, "Scene 1"), (tasks[1].IsOverdue, tasks[1].NodeTitle));
        Assert.False(tasks[0].IsOverdue);
        Assert.True(tasks[2].IsDone);

        await Run<GoalsService>(s => s.UpdateTaskAsync(b, "Fix the opening line", null, null));
        await Run<GoalsService>(s => s.DeleteTaskAsync(c));
        tasks = await Run<GoalsService, IReadOnlyList<TaskItem>>(s => s.ListTasksAsync(project));
        Assert.Equal(["Fix the opening line", "Outline act two"], tasks.Select(t => t.Title));
        Assert.Null(tasks[0].NodeId);

        await Assert.ThrowsAsync<AppValidationException>(() => Run<GoalsService, Guid>(s => s.AddTaskAsync(project, "  ")));
        await Assert.ThrowsAsync<NotFoundException>(() => Run<GoalsService, Guid>(s => s.AddTaskAsync(project, "x", nodeId: Guid.NewGuid())));
    }
}
