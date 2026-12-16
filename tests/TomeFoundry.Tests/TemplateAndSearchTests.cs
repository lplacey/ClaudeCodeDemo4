using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TomeFoundry.Application;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Application.Projects;
using TomeFoundry.Application.Research;
using TomeFoundry.Application.Search;
using TomeFoundry.Application.StoryBible;
using TomeFoundry.Application.Templates;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Projects;
using TomeFoundry.Domain.StoryBible;
using TomeFoundry.Infrastructure.Persistence;
using TomeFoundry.Infrastructure.Search;

namespace TomeFoundry.Tests;

/// <summary>Project templates (catalog 1.3, 1.4, 1.20, 4.7–4.11) and search over all content (1.14, 15.10), against LocalDB.</summary>
public sealed class TemplateAndSearchTests(LocalDbFixture database) : ServiceTestBase(database), IClassFixture<LocalDbFixture>
{
    private static string Shape(ManuscriptTree tree) =>
        string.Join(" | ", tree.Nodes.Where(n => !n.NodeType.IsContainer()).Select(n => $"{new string('-', n.Depth - 1)}{n.Title}"));

    private Task<IReadOnlyList<SearchResult>> SearchAsync(string query, Guid? project = null, Guid? asUser = null) =>
        Run<SearchService, IReadOnlyList<SearchResult>>(s => s.SearchAsync(query, project), asUser);

    [Fact]
    public void EveryBuiltInTemplateLoadsWithAStructure()
    {
        var templates = TemplateService.LoadBuiltIn();
        Assert.Equal(
            ["three-act", "heros-journey", "save-the-cat", "freytags-pyramid", "short-story", "nonfiction", "screenplay", "stage-play"],
            templates.Select(t => t.Key));
        Assert.All(templates, t =>
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Definition.Name));
            Assert.NotEmpty(t.Definition.Body);
        });
        Assert.Equal(15, templates.Single(t => t.Key == "save-the-cat").Definition.AllNodes().Count(n => n.Type == ManuscriptNodeType.Chapter));
        Assert.Equal(12, templates.Single(t => t.Key == "heros-journey").Definition.AllNodes().Count(n => n.Type == ManuscriptNodeType.Chapter));
    }

    [Fact]
    public async Task EveryTemplateCreatesAProjectThatFollowsTheStructureRules()
    {
        var keys = (await Run<TemplateService, IReadOnlyList<TemplateSummary>>(s => s.ListAsync())).Select(t => t.Key).ToList();
        Assert.Equal(TemplateService.BlankKey, keys[0]);
        foreach (var key in keys)
        {
            var created = await Run<TemplateService, TemplateProject>(s => s.CreateProjectAsync(new ProjectInput { Title = key }, key));
            var tree = await TreeAsync(created.ProjectId);
            Assert.NotNull(created.FirstDocumentId);
            Assert.Equal(tree.FirstDocument()!.Id, created.FirstDocumentId);
            Assert.Contains(tree.Nodes, n => n.NodeType == ManuscriptNodeType.Scene);
        }
    }

    [Fact]
    public async Task AStoryStructureTemplateBringsBeatsGuidanceAndStoryBibleEntries()
    {
        var created = await Run<TemplateService, TemplateProject>(s => s.CreateProjectAsync(new ProjectInput { Title = "Quest" }, "three-act"));
        var tree = await TreeAsync(created.ProjectId);
        Assert.StartsWith("Title Page | Act I: Setup | -Opening | --Scene 1 | -Inciting Incident", Shape(tree));
        var climax = tree.Nodes.Single(n => n.Title == "Climax");
        Assert.True(climax.HasSummary);
        Assert.Contains("decisive confrontation", (await Run<ManuscriptService, NodeDetails>(s => s.GetDetailsAsync(climax.Id))).Summary);

        var elements = await Run<StoryBibleService, IReadOnlyList<StoryElementSummary>>(s => s.ListAsync(created.ProjectId));
        Assert.Equal(["Protagonist", "Antagonist", "The ordinary world", "Central theme"], elements.Select(e => e.Name));
        var hero = await Run<StoryBibleService, StoryElementDetails>(s => s.GetAsync(elements[0].Id));
        Assert.Equal(StoryElementType.Character.DefaultFields(), hero.Fields.Select(f => f.Name));
    }

    [Fact]
    public async Task WritersSaveTheirOwnTemplatesFromAProject()
    {
        var project = await NewProjectAsync("Series book one");
        var tree = await TreeAsync(project);
        var scene = tree.Nodes.First(n => n.NodeType == ManuscriptNodeType.Scene).Id;
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content("Recurring opening line")));
        var stashed = await Run<ManuscriptService, Guid>(s => s.CreateAsync(project, ManuscriptNodeType.Chapter, title: "Stashed chapter"));
        await Run<ManuscriptService>(s => s.StashAsync(stashed));
        await Run<StoryBibleService, Guid>(s => s.CreateAsync(project, StoryElementType.Character, "Detective Rook"));

        var withText = await Run<TemplateService, string>(s => s.SaveFromProjectAsync(project, "Series", "My series layout", includeText: true, includeStoryBible: true));
        var bare = await Run<TemplateService, string>(s => s.SaveFromProjectAsync(project, "Series (structure only)", null, includeText: false, includeStoryBible: false));

        var mine = (await Run<TemplateService, IReadOnlyList<TemplateSummary>>(s => s.ListAsync())).Where(t => t.IsCustom).ToList();
        Assert.Equal(["Series", "Series (structure only)"], mine.Select(t => t.Name));
        Assert.Equal((1, 1, 1), (mine[0].Chapters, mine[0].Scenes, mine[0].StoryElements));

        var book2 = await Run<TemplateService, TemplateProject>(s => s.CreateProjectAsync(new ProjectInput { Title = "Book two" }, withText));
        Assert.Equal(Shape(tree), Shape(await TreeAsync(book2.ProjectId)));
        Assert.Contains("Recurring opening line", (await Run<ManuscriptService, NodeContent>(s => s.GetContentAsync(book2.FirstDocumentId!.Value))).ContentJson);
        Assert.Equal("Detective Rook", Assert.Single(await Run<StoryBibleService, IReadOnlyList<StoryElementSummary>>(s => s.ListAsync(book2.ProjectId))).Name);

        var book3 = await Run<TemplateService, TemplateProject>(s => s.CreateProjectAsync(new ProjectInput { Title = "Book three" }, bare));
        Assert.Equal("", (await Run<ManuscriptService, NodeContent>(s => s.GetContentAsync(book3.FirstDocumentId!.Value))).ContentJson);
        Assert.Empty(await Run<StoryBibleService, IReadOnlyList<StoryElementSummary>>(s => s.ListAsync(book3.ProjectId)));

        // Other writers don't see or use them.
        var stranger = Guid.NewGuid();
        Assert.DoesNotContain(await Run<TemplateService, IReadOnlyList<TemplateSummary>>(s => s.ListAsync(), stranger), t => t.IsCustom);
        await Assert.ThrowsAsync<NotFoundException>(() => Run<TemplateService, TemplateProject>(s => s.CreateProjectAsync(new ProjectInput { Title = "x" }, withText), stranger));
        await Assert.ThrowsAsync<NotFoundException>(() => Run<TemplateService>(s => s.DeleteAsync(withText), stranger));

        await Run<TemplateService>(s => s.DeleteAsync(withText));
        Assert.Single(await Run<TemplateService, IReadOnlyList<TemplateSummary>>(s => s.ListAsync()), t => t.IsCustom);
    }

    [Fact]
    public async Task SearchFindsManuscriptResearchAndStoryBibleContent()
    {
        var project = await NewProjectAsync("Lighthouse");
        var tree = await TreeAsync(project);
        var scene = tree.Nodes.First(n => n.NodeType == ManuscriptNodeType.Scene).Id;
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content("The keeper climbed the spiral staircase at dusk")));
        var note = await Run<ResearchService, Guid>(s => s.CreateNoteAsync(project, "Fresnel lenses"));
        await Run<ResearchService, DateTimeOffset>(s => s.SaveContentAsync(note, Content("Invented by Augustin Fresnel in 1822")));
        var keeper = await Run<StoryBibleService, Guid>(s => s.CreateAsync(project, StoryElementType.Character, "Elias Penrose"));
        var input = StoryElementInput.From(await Run<StoryBibleService, StoryElementDetails>(s => s.GetAsync(keeper)));
        input.Fields[0].Value = "Elias Spiral Penrose";
        await Run<StoryBibleService>(s => s.UpdateAsync(keeper, input));

        var hits = await SearchAsync("spiral");
        Assert.Equal([SearchKinds.Manuscript, SearchKinds.StoryElement], hits.Select(h => h.Kind).Order());
        var sceneHit = hits.Single(h => h.Kind == SearchKinds.Manuscript);
        Assert.Equal(("Scene 1", "Chapter 1", "Lighthouse", ManuscriptNodeType.Scene), (sceneHit.Title, sceneHit.Location, sceneHit.ProjectTitle, sceneHit.NodeType));
        Assert.Contains("spiral staircase", sceneHit.Snippet);
        Assert.Equal("Research", Assert.Single(await SearchAsync("fresnel 1822")).Location);
        Assert.Equal("Characters", Assert.Single(await SearchAsync("penrose")).Location);

        // Project search on the dashboard finds projects by their content too.
        Assert.Contains(await Run<ProjectService, IReadOnlyList<ProjectSummary>>(s => s.ListAsync("staircase")), p => p.Id == project);

        // Renames, stashing and deletes are reflected.
        await Run<ManuscriptService>(s => s.RenameAsync(scene, "The climb"));
        Assert.Equal("The climb", Assert.Single(await SearchAsync("staircase")).Title);
        await Run<ManuscriptService>(s => s.StashAsync(scene));
        var stashedHit = Assert.Single(await SearchAsync("staircase"));
        Assert.Equal(("Stash", true), (stashedHit.Location, stashedHit.IsStashed));
        await Run<ManuscriptService>(s => s.DeleteAsync(scene));
        Assert.Empty(await SearchAsync("staircase"));
        await Run<ResearchService>(s => s.DeleteAsync(note));
        Assert.Empty(await SearchAsync("fresnel"));
    }

    [Fact]
    public async Task SearchOnlyCoversProjectsTheUserCanSee()
    {
        var project = await NewProjectAsync("Private diary");
        await Run<StoryBibleService, Guid>(s => s.CreateAsync(project, StoryElementType.Location, "Quixotic Quay"));
        var stranger = Guid.NewGuid();
        Assert.Empty(await SearchAsync("quixotic", asUser: stranger));
        await Assert.ThrowsAsync<NotFoundException>(() => SearchAsync("quixotic", project, stranger));

        var viewer = await AddMemberAsync(project, ProjectRole.Viewer);
        Assert.Single(await SearchAsync("quixotic", project, viewer));

        await Run<ProjectService>(s => s.DeleteAsync(project));
        Assert.Empty(await SearchAsync("quixotic"));
    }

    [Fact]
    public async Task StartUpRebuildsAnIndexFromBeforePhase15()
    {
        var project = await NewProjectAsync("Rebuilt");
        var scene = (await TreeAsync(project)).Nodes.First(n => n.NodeType == ManuscriptNodeType.Scene).Id;
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content("zephyr winds")));
        var index = Services.GetRequiredService<LuceneSearchIndex>();
        index.Reset(contentVersion: 1); // what an older version left behind (here: nothing at all)
        Assert.Empty(await SearchAsync("zephyr"));

        await DatabaseInitializer.InitializeAsync(Services);
        Assert.Equal(SearchKinds.ContentVersion, index.ContentVersion);
        Assert.Single(await SearchAsync("zephyr"));
        Assert.Contains(await SearchAsync("rebuilt"), h => h.Kind == SearchKinds.Project);
    }
}
