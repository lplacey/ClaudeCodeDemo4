using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application;
using TomeFoundry.Application.Export;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Application.Research;
using TomeFoundry.Application.StoryBible;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Projects;
using TomeFoundry.Domain.StoryBible;

namespace TomeFoundry.Tests;

/// <summary>The Stash (catalog 3.11, 4.26, 7.19, 7.20) and recovering deleted items (16.17), against LocalDB.</summary>
public sealed class StashAndRecoveryTests(LocalDbFixture database) : ServiceTestBase(database), IClassFixture<LocalDbFixture>
{
    private static string Shape(ManuscriptTree tree) =>
        string.Join(" | ", tree.Nodes.Where(n => !n.NodeType.IsContainer()).Select(n => $"{new string('-', n.Depth - 1)}{n.Title}"));

    private async Task<(Guid Project, Guid Chapter, Guid Scene)> NewNovelAsync()
    {
        var project = await NewProjectAsync();
        var tree = await TreeAsync(project);
        return (project, tree.Nodes.First(n => n.NodeType == ManuscriptNodeType.Chapter).Id, tree.Nodes.First(n => n.NodeType == ManuscriptNodeType.Scene).Id);
    }

    [Fact]
    public async Task StashedScenesLeaveTheManuscriptItsCountsAndExportsAndComeBack()
    {
        var (project, chapter, scene1) = await NewNovelAsync();
        var scene2 = await Run<ManuscriptService, Guid>(s => s.CreateAsync(project, ManuscriptNodeType.Scene, chapter, title: "Cut scene"));
        var scene3 = await Run<ManuscriptService, Guid>(s => s.CreateAsync(project, ManuscriptNodeType.Scene, chapter, title: "Last scene"));
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene2, Content("unused darling words")));

        await Run<ManuscriptService>(s => s.StashAsync(scene2));

        var tree = await TreeAsync(project);
        Assert.Equal("Title Page | Chapter 1 | -Scene 1 | -Last scene | About the Author", Shape(tree));
        Assert.Equal([0, 1], tree.ChildrenOf(chapter).Select(n => n.SortOrder));
        Assert.Equal(0, tree.TotalWords(tree.Section(ManuscriptNodeType.Body).Id));
        var stashed = Assert.Single(await Run<ManuscriptService, IReadOnlyList<StashedNode>>(s => s.ListStashedAsync(project)));
        Assert.Equal(("Cut scene", 3, "unused darling words"), (stashed.Title, stashed.Words, stashed.Preview));

        var compiled = await Run<ExportService, CompiledManuscript>(s => s.CompileAsync(project, new ExportOptions { SceneTitles = true }));
        Assert.DoesNotContain(compiled.Items, i => i.Title == "Cut scene");
        Assert.DoesNotContain("darling", TomeFoundry.Application.Formats.Pm.PlainText(compiled.Items.SelectMany(i => i.Blocks ?? [])));

        // It goes back to the end of its chapter.
        Assert.Equal(chapter, await Run<ManuscriptService, Guid>(s => s.UnstashAsync(scene2)));
        tree = await TreeAsync(project);
        Assert.Equal("Title Page | Chapter 1 | -Scene 1 | -Last scene | -Cut scene | About the Author", Shape(tree));
        Assert.Empty(await Run<ManuscriptService, IReadOnlyList<StashedNode>>(s => s.ListStashedAsync(project)));
        _ = (scene1, scene3);
    }

    [Fact]
    public async Task StashingAChapterTakesItsScenesAndUnstashingFallsBackToTheManuscript()
    {
        var (project, chapter, scene) = await NewNovelAsync();
        var part = await Run<ManuscriptService, Guid>(s => s.CreateAsync(project, ManuscriptNodeType.Part, title: "Part One"));
        await Run<ManuscriptService>(s => s.MoveAsync(chapter, part, 0));
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content("five words in this scene")));
        await Run<ManuscriptService>(s => s.StashAsync(chapter));

        Assert.Equal("Title Page | Part One | About the Author", Shape(await TreeAsync(project)));
        Assert.Equal(5, Assert.Single(await Run<ManuscriptService, IReadOnlyList<StashedNode>>(s => s.ListStashedAsync(project))).Words);

        // With its part gone, the chapter returns to the end of the manuscript, scenes and all.
        await Run<ManuscriptService>(s => s.DeleteAsync(part));
        Assert.Equal((await TreeAsync(project)).Section(ManuscriptNodeType.Body).Id, await Run<ManuscriptService, Guid>(s => s.UnstashAsync(chapter)));
        Assert.Equal("Title Page | Chapter 1 | -Scene 1 | About the Author", Shape(await TreeAsync(project)));
    }

    [Fact]
    public async Task SectionsCantBeStashedAndViewersCantStash()
    {
        var (project, chapter, _) = await NewNovelAsync();
        var body = (await TreeAsync(project)).Section(ManuscriptNodeType.Body).Id;
        await Assert.ThrowsAsync<AppValidationException>(() => Run<ManuscriptService>(s => s.StashAsync(body)));

        var viewer = await AddMemberAsync(project, ProjectRole.Viewer);
        await Assert.ThrowsAsync<ForbiddenException>(() => Run<ManuscriptService>(s => s.StashAsync(chapter), viewer));
    }

    [Fact]
    public async Task IdeasAndStoryElementsCanBeStashed()
    {
        var project = await NewProjectAsync();
        var idea = await Run<ResearchService, Guid>(s => s.CreateIdeaAsync(project, "A twist"));
        var note = await Run<ResearchService, Guid>(s => s.CreateNoteAsync(project, "Library note"));
        var plot = await Run<StoryBibleService, Guid>(s => s.CreateAsync(project, StoryElementType.Plot, "The heist subplot"));

        Assert.Equal(["Library note"], (await Run<ResearchService, IReadOnlyList<ResearchSummary>>(s => s.ListAsync(project))).Select(r => r.Title));
        Assert.Equal(["A twist"], (await Run<ResearchService, IReadOnlyList<ResearchSummary>>(s => s.ListStashedAsync(project))).Select(r => r.Title));

        await Run<StoryBibleService>(s => s.SetStashedAsync(plot, true));
        Assert.Empty(await Run<StoryBibleService, IReadOnlyList<StoryElementSummary>>(s => s.ListAsync(project)));
        Assert.Single(await Run<StoryBibleService, IReadOnlyList<StoryElementSummary>>(s => s.ListAsync(project, stashed: true)));

        await Run<ResearchService>(s => s.SetStashedAsync(idea, false));
        await Run<ResearchService>(s => s.SetStashedAsync(note, true));
        Assert.Equal(["A twist"], (await Run<ResearchService, IReadOnlyList<ResearchSummary>>(s => s.ListAsync(project))).Select(r => r.Title));
    }

    [Fact]
    public async Task DeletedItemsCanBeRestoredWithEverythingDeletedWithThem()
    {
        var (project, chapter, scene) = await NewNovelAsync();
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content("words worth keeping")));
        var other = await Run<ManuscriptService, Guid>(s => s.CreateAsync(project, ManuscriptNodeType.Chapter, title: "Chapter 2"));
        await Run<ManuscriptService>(s => s.DeleteAsync(chapter));
        await Run<ManuscriptService>(s => s.DeleteAsync(other));

        var deleted = await Run<ManuscriptService, IReadOnlyList<TomeFoundry.Application.Versioning.DeletedItem>>(s => s.ListDeletedAsync(project));
        Assert.Equal(["Chapter 2", "Chapter 1"], deleted.Select(d => d.Title));
        Assert.Equal((2, 3), (deleted[1].Items, deleted[1].Words));

        await Run<ManuscriptService>(s => s.RestoreDeletedAsync(chapter));
        var tree = await TreeAsync(project);
        Assert.Equal("Title Page | Chapter 1 | -Scene 1 | About the Author", Shape(tree));
        Assert.Contains("words worth keeping", (await Run<ManuscriptService, NodeContent>(s => s.GetContentAsync(scene))).ContentJson);
        Assert.Equal(3, tree.TotalWords(chapter));
        Assert.Equal(["Chapter 2"], (await Run<ManuscriptService, IReadOnlyList<TomeFoundry.Application.Versioning.DeletedItem>>(s => s.ListDeletedAsync(project))).Select(d => d.Title));

        var viewer = await AddMemberAsync(project, ProjectRole.Viewer);
        await Assert.ThrowsAsync<ForbiddenException>(() => Run<ManuscriptService>(s => s.RestoreDeletedAsync(other), viewer));
        await Assert.ThrowsAsync<NotFoundException>(() => Run<ManuscriptService>(s => s.RestoreDeletedAsync(Guid.NewGuid())));
    }

    [Fact]
    public async Task ASceneDeletedOnItsOwnIsListedSeparatelyFromItsChapter()
    {
        var (project, chapter, scene) = await NewNovelAsync();
        await Run<ManuscriptService>(s => s.DeleteAsync(scene));
        await DbAsync(db => db.ManuscriptNodes.IgnoreQueryFilters().Where(n => n.Id == scene)
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.UpdatedUtc, n => n.UpdatedUtc.AddMinutes(-10))));
        await Run<ManuscriptService>(s => s.DeleteAsync(chapter));

        var deleted = await Run<ManuscriptService, IReadOnlyList<TomeFoundry.Application.Versioning.DeletedItem>>(s => s.ListDeletedAsync(project));
        Assert.Equal(["Chapter 1", "Scene 1"], deleted.Select(d => d.Title));

        // The scene's chapter is still deleted, so it comes back into the manuscript.
        await Run<ManuscriptService>(s => s.RestoreDeletedAsync(scene));
        Assert.Equal("Title Page | Scene 1 | About the Author", Shape(await TreeAsync(project)));
    }
}
