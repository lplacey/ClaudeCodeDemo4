using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TomeFoundry.Application;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Application.Projects;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Projects;
using TomeFoundry.Infrastructure.Persistence;

namespace TomeFoundry.Tests;

/// <summary>The manuscript tree and its documents, against LocalDB with the real migrations.</summary>
public sealed class ManuscriptServiceTests : IClassFixture<LocalDbFixture>, IDisposable
{
    private readonly TestCurrentUser user = new();
    private readonly TempFolder storage = new();
    private readonly ServiceProvider services;

    public ManuscriptServiceTests(LocalDbFixture database) => services = database.CreateServices(user, storage.Path);

    public void Dispose()
    {
        services.Dispose();
        storage.Dispose();
    }

    private async Task<T> Run<T>(Func<ManuscriptService, Task<T>> work, Guid? asUser = null)
    {
        var previous = user.UserId;
        user.UserId = asUser ?? previous;
        try
        {
            using var scope = services.CreateScope();
            return await work(scope.ServiceProvider.GetRequiredService<ManuscriptService>());
        }
        finally
        {
            user.UserId = previous;
        }
    }

    private Task Run(Func<ManuscriptService, Task> work, Guid? asUser = null) => Run(async s => { await work(s); return 0; }, asUser);

    private async Task<Guid> NewProjectAsync(string title = "Novel")
    {
        using var scope = services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ProjectService>().CreateAsync(new ProjectInput { Title = title });
    }

    private Task<ManuscriptTree> Tree(Guid projectId) => Run(s => s.GetTreeAsync(projectId));

    private static string Doc(string text) =>
        $$"""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"{{text}}"}]}]}""";

    private static ContentUpdate Content(string text) => new(Doc(text), text);

    private static string Shape(ManuscriptTree tree) =>
        string.Join(" | ", tree.Nodes.Select(n => $"{new string('-', n.Depth)}{n.NodeType}:{n.Title}"));

    [Fact]
    public async Task NewProjectsStartWithTheDefaultManuscript()
    {
        var projectId = await NewProjectAsync();
        var tree = await Tree(projectId);

        Assert.Equal(
            "FrontMatter:Front Matter | -Page:Title Page | Body:Manuscript | -Chapter:Chapter 1 | --Scene:Scene 1 | BackMatter:Back Matter | -Page:About the Author",
            Shape(tree));
        Assert.Equal("Scene 1", tree.FirstDocument()!.Title);
    }

    [Fact]
    public async Task ProjectsWithoutAManuscriptGetSectionsOnFirstUse()
    {
        var projectId = await NewProjectAsync();
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TomeFoundryDbContext>();
            await db.ManuscriptNodes.Where(n => n.ProjectId == projectId).ExecuteDeleteAsync();
        }

        var tree = await Tree(projectId);
        Assert.Equal("FrontMatter:Front Matter | Body:Manuscript | BackMatter:Back Matter", Shape(tree));
    }

    [Fact]
    public async Task CreatesWithSensibleTitlesAndPositions()
    {
        var projectId = await NewProjectAsync();
        var tree = await Tree(projectId);
        var chapter1 = tree.Nodes.Single(n => n.Title == "Chapter 1");

        var chapter2 = await Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Chapter, afterSiblingId: chapter1.Id));
        var scene2 = await Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Scene, parentId: chapter1.Id));
        var prologue = await Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Chapter, title: "  Prologue  "));
        var dedication = await Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Page, title: "Dedication"));

        tree = await Tree(projectId);
        Assert.Equal("Chapter 2", tree.Find(chapter2)!.Title);
        Assert.Equal("Scene 2", tree.Find(scene2)!.Title);
        Assert.Equal("Prologue", tree.Find(prologue)!.Title);
        Assert.Equal(
            "FrontMatter:Front Matter | -Page:Title Page | -Page:Dedication | Body:Manuscript | -Chapter:Chapter 1 | --Scene:Scene 1 | --Scene:Scene 2 | -Chapter:Chapter 2 | -Chapter:Prologue | BackMatter:Back Matter | -Page:About the Author",
            Shape(tree));
        Assert.Equal(dedication, tree.Nodes.Single(n => n.Title == "Dedication").Id);
    }

    [Theory]
    [InlineData(ManuscriptNodeType.Page, ManuscriptNodeType.Body, "Pages belong in front or back matter.")]
    [InlineData(ManuscriptNodeType.Chapter, ManuscriptNodeType.FrontMatter, "Chapters belong in the manuscript.")]
    [InlineData(ManuscriptNodeType.Scene, ManuscriptNodeType.BackMatter, "Scenes belong in the manuscript.")]
    [InlineData(ManuscriptNodeType.Chapter, ManuscriptNodeType.Chapter, "A chapter can't be inside another chapter.")]
    [InlineData(ManuscriptNodeType.Part, ManuscriptNodeType.Chapter, "A part can't be inside another part or a chapter.")]
    [InlineData(ManuscriptNodeType.Folder, ManuscriptNodeType.Scene, "A scene can't contain other items.")]
    public async Task EnforcesWhatCanContainWhat(ManuscriptNodeType child, ManuscriptNodeType parentType, string message)
    {
        var projectId = await NewProjectAsync();
        var parent = (await Tree(projectId)).Nodes.First(n => n.NodeType == parentType);

        var error = await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.CreateAsync(projectId, child, parentId: parent.Id)));
        Assert.Equal(message, error.Message);
    }

    [Fact]
    public async Task MovesScenesBetweenChaptersAndKeepsOrderDense()
    {
        var projectId = await NewProjectAsync();
        var tree = await Tree(projectId);
        var chapter1 = tree.Nodes.Single(n => n.Title == "Chapter 1");
        var scene1 = tree.Nodes.Single(n => n.Title == "Scene 1");
        var scene2 = await Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Scene, parentId: chapter1.Id));
        var chapter2 = await Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Chapter));
        var other = await Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Scene, parentId: chapter2, title: "Other"));

        await Run(s => s.MoveAsync(scene1.Id, chapter2, 0));

        tree = await Tree(projectId);
        Assert.Equal([scene2], tree.ChildrenOf(chapter1.Id).Select(n => n.Id));
        Assert.Equal([scene1.Id, other], tree.ChildrenOf(chapter2).Select(n => n.Id));
        Assert.Equal([0, 1], tree.ChildrenOf(chapter2).Select(n => n.SortOrder));
        Assert.Equal([0], tree.ChildrenOf(chapter1.Id).Select(n => n.SortOrder));

        // Reorder within the same parent.
        await Run(s => s.MoveAsync(other, chapter2, 0));
        Assert.Equal([other, scene1.Id], (await Tree(projectId)).ChildrenOf(chapter2).Select(n => n.Id));
    }

    [Fact]
    public async Task MovingChecksTheWholeSubtreeAndRejectsCycles()
    {
        var projectId = await NewProjectAsync();
        var tree = await Tree(projectId);
        var chapter1 = tree.Nodes.Single(n => n.Title == "Chapter 1");
        var part = await Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Part));
        var folder = await Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Folder, parentId: chapter1.Id));

        // A chapter (with its scenes) can go into a part...
        await Run(s => s.MoveAsync(chapter1.Id, part, 0));
        Assert.Equal(part, (await Tree(projectId)).Find(chapter1.Id)!.ParentId);

        // ...but the part can't go into a folder that sits inside its own chapter, nor a chapter into its own folder.
        var cycle = await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.MoveAsync(part, folder, 0)));
        Assert.Equal("An item can't be moved inside itself.", cycle.Message);
        await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.MoveAsync(chapter1.Id, folder, 0)));

        // A folder holding a chapter can't be moved under another chapter.
        var chapter2 = await Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Chapter));
        var holder = await Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Folder));
        var chapter3 = await Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Chapter, parentId: holder));
        var nested = await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.MoveAsync(holder, chapter2, 0)));
        Assert.Equal("A chapter can't be inside another chapter.", nested.Message);
        Assert.Equal(holder, (await Tree(projectId)).Find(chapter3)!.ParentId);

        var body = (await Tree(projectId)).Section(ManuscriptNodeType.Body);
        await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.MoveAsync(body.Id, part, 0)));
    }

    [Fact]
    public async Task SavesContentAndRecountsWords()
    {
        var projectId = await NewProjectAsync();
        var scene = (await Tree(projectId)).Nodes.Single(n => n.Title == "Scene 1");

        var result = await Run(s => s.SaveContentAsync(scene.Id, new ContentUpdate(Doc("The sea was angry that day."), "The sea was angry that day.")));

        Assert.Equal(6, result.WordCount);
        Assert.Equal(27, result.CharacterCount);
        Assert.Equal(Doc("The sea was angry that day."), (await Run(s => s.GetContentAsync(scene.Id))).ContentJson);
        var tree = await Tree(projectId);
        Assert.Equal(6, tree.Find(scene.Id)!.WordCount);
        Assert.Equal(6, tree.TotalWords(tree.Section(ManuscriptNodeType.Body).Id));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]
    [InlineData("""{"type":"paragraph"}""")]
    public async Task RejectsContentThatIsNotAnEditorDocument(string json)
    {
        var projectId = await NewProjectAsync();
        var scene = (await Tree(projectId)).Nodes.Single(n => n.Title == "Scene 1");

        await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.SaveContentAsync(scene.Id, new ContentUpdate(json, "x"))));
    }

    [Fact]
    public async Task SectionsHoldNoTextAndCannotBeDeleted()
    {
        var projectId = await NewProjectAsync();
        var body = (await Tree(projectId)).Section(ManuscriptNodeType.Body);

        await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.SaveContentAsync(body.Id, Content("x"))));
        await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.DeleteAsync(body.Id)));
        await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.RenameAsync(body.Id, "Book")));
    }

    [Fact]
    public async Task SplitsADocumentIntoTwo()
    {
        var projectId = await NewProjectAsync();
        var scene = (await Tree(projectId)).Nodes.Single(n => n.Title == "Scene 1");

        var second = await Run(s => s.SplitAsync(scene.Id, Content("First half"), Content("Second half here")));

        var tree = await Tree(projectId);
        var chapter = tree.Nodes.Single(n => n.Title == "Chapter 1");
        Assert.Equal([scene.Id, second], tree.ChildrenOf(chapter.Id).Select(n => n.Id));
        Assert.Equal("Scene 1 (continued)", tree.Find(second)!.Title);
        Assert.Equal(2, tree.Find(scene.Id)!.WordCount);
        Assert.Equal(3, tree.Find(second)!.WordCount);
        Assert.Contains("Second half here", (await Run(s => s.GetContentAsync(second))).ContentJson);
    }

    [Fact]
    public async Task MergesWithTheNextSiblingOfTheSameType()
    {
        var projectId = await NewProjectAsync();
        var tree = await Tree(projectId);
        var chapter1 = tree.Nodes.Single(n => n.Title == "Chapter 1");
        var scene1 = tree.Nodes.Single(n => n.Title == "Scene 1");
        var chapter2 = await Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Chapter));
        var scene2 = await Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Scene, parentId: chapter2));
        await Run(s => s.SaveContentAsync(chapter1.Id, Content("One two")));
        await Run(s => s.SaveContentAsync(chapter2, Content("three")));

        await Run(s => s.MergeWithNextAsync(chapter1.Id));

        tree = await Tree(projectId);
        Assert.Null(tree.Find(chapter2));
        Assert.Equal([scene1.Id, scene2], tree.ChildrenOf(chapter1.Id).Select(n => n.Id));
        Assert.Equal(3, tree.Find(chapter1.Id)!.WordCount);
        var json = (await Run(s => s.GetContentAsync(chapter1.Id))).ContentJson;
        Assert.True(json.IndexOf("One two", StringComparison.Ordinal) < json.IndexOf("three", StringComparison.Ordinal));

        // The last scene in a chapter has nothing to merge with.
        await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.MergeWithNextAsync(scene2)));
    }

    [Fact]
    public async Task DeletingRemovesTheSubtreeAndRenumbers()
    {
        var projectId = await NewProjectAsync();
        var tree = await Tree(projectId);
        var chapter1 = tree.Nodes.Single(n => n.Title == "Chapter 1");
        var chapter2 = await Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Chapter));
        await Run(s => s.SaveContentAsync(tree.Nodes.Single(n => n.Title == "Scene 1").Id, Content("gone")));

        await Run(s => s.DeleteAsync(chapter1.Id));

        tree = await Tree(projectId);
        Assert.Null(tree.Find(chapter1.Id));
        Assert.DoesNotContain(tree.Nodes, n => n.Title == "Scene 1");
        Assert.Equal(0, tree.Find(chapter2)!.SortOrder);
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TomeFoundryDbContext>();
        Assert.True(await db.ManuscriptContents.IgnoreQueryFilters().Where(c => c.ProjectId == projectId).AllAsync(c => c.IsDeleted));
    }

    [Fact]
    public async Task ContinuousViewListsDocumentsInReadingOrder()
    {
        var projectId = await NewProjectAsync();
        var tree = await Tree(projectId);
        var chapter1 = tree.Nodes.Single(n => n.Title == "Chapter 1");
        await Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Scene, parentId: chapter1.Id, title: "Second"));
        await Run(s => s.SaveContentAsync(chapter1.Id, Content("Opening")));

        var docs = await Run(s => s.GetDocumentsAsync(chapter1.Id));

        Assert.Equal(["Chapter 1", "Scene 1", "Second"], docs.Select(d => d.Title));
        Assert.Equal([0, 1, 1], docs.Select(d => d.Depth));
        Assert.Contains("Opening", docs[0].ContentJson);

        var body = (await Tree(projectId)).Section(ManuscriptNodeType.Body);
        Assert.Equal(["Chapter 1", "Scene 1", "Second"], (await Run(s => s.GetDocumentsAsync(body.Id))).Select(d => d.Title));
    }

    [Fact]
    public async Task UpdatesDetailsAndFavorites()
    {
        var projectId = await NewProjectAsync();
        var scene = (await Tree(projectId)).Nodes.Single(n => n.Title == "Scene 1");

        await Run(s => s.UpdateDetailsAsync(scene.Id, new NodeDetailsInput { Title = "The Storm", Status = NodeStatus.Drafted, Summary = "  A ship founders.  " }));
        await Run(s => s.SetFavoriteAsync(scene.Id, true));

        var details = await Run(s => s.GetDetailsAsync(scene.Id));
        Assert.Equal(("The Storm", NodeStatus.Drafted, "A ship founders.", true), (details.Title, details.Status, details.Summary, details.IsFavorite));
        var summary = (await Tree(projectId)).Find(scene.Id)!;
        Assert.True(summary.HasSummary && summary.IsFavorite);
        await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.UpdateDetailsAsync(scene.Id, new NodeDetailsInput { Title = " " })));
    }

    [Fact]
    public async Task RespectsProjectPermissions()
    {
        var projectId = await NewProjectAsync();
        var scene = (await Tree(projectId)).Nodes.Single(n => n.Title == "Scene 1");
        var stranger = Guid.NewGuid();
        var viewer = Guid.NewGuid();
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TomeFoundryDbContext>();
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = viewer, Role = ProjectRole.Viewer });
            (await db.Projects.SingleAsync(p => p.Id == projectId)).Visibility = ProjectVisibility.Shared;
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.GetTreeAsync(projectId), stranger));
        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.GetContentAsync(scene.Id), stranger));
        Assert.NotEmpty((await Run(s => s.GetTreeAsync(projectId), viewer)).Nodes);
        await Assert.ThrowsAsync<ForbiddenException>(() => Run(s => s.SaveContentAsync(scene.Id, Content("hijack")), viewer));
        await Assert.ThrowsAsync<ForbiddenException>(() => Run(s => s.CreateAsync(projectId, ManuscriptNodeType.Chapter), viewer));
        await Assert.ThrowsAsync<ForbiddenException>(() => Run(s => s.DeleteAsync(scene.Id), viewer));
    }

    [Fact]
    public void TreeHelpersFindChaptersAndTotals()
    {
        var body = Guid.NewGuid();
        var chapter = Guid.NewGuid();
        var scene = Guid.NewGuid();
        var tree = new ManuscriptTree(
        [
            new NodeSummary(body, null, ManuscriptNodeType.Body, "Manuscript", 0, 0, NodeStatus.None, false, false, 0),
            new NodeSummary(chapter, body, ManuscriptNodeType.Chapter, "Chapter 1", 0, 1, NodeStatus.None, false, false, 10),
            new NodeSummary(scene, chapter, ManuscriptNodeType.Scene, "Scene 1", 0, 2, NodeStatus.None, false, false, 25),
        ]);

        Assert.Equal(35, tree.TotalWords(body));
        Assert.Equal(chapter, tree.ChapterOf(scene)!.Id);
        Assert.Null(tree.ChapterOf(body));
        Assert.Equal(scene, tree.FirstDocument()!.Id);
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("  one  ", 1)]
    [InlineData("It was a dark—and stormy—night.\nThe end.", 7)] // dash-joined words count once, as in the editor
    public void CountsWordsLikeTheEditor(string text, int words) => Assert.Equal(words, WordCounter.Words(text));

    [Fact]
    public void MergingDocumentsAppendsBlocks()
    {
        var merged = ManuscriptService.MergeDocuments(Doc("a"), Doc("b"));
        Assert.Equal("""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"a"}]},{"type":"paragraph","content":[{"type":"text","text":"b"}]}]}""", merged);
        Assert.Equal("""{"type":"doc","content":[]}""", ManuscriptService.MergeDocuments(null, ""));
    }
}
