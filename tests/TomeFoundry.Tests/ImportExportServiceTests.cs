using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TomeFoundry.Application;
using TomeFoundry.Application.Export;
using TomeFoundry.Application.Import;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Application.Projects;
using TomeFoundry.Application.Research;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Projects;
using TomeFoundry.Domain.Research;
using TomeFoundry.Infrastructure.Persistence;

namespace TomeFoundry.Tests;

/// <summary>Import into new and existing projects, compiling and exporting, against LocalDB with the real migrations.</summary>
public sealed class ImportExportServiceTests : IClassFixture<LocalDbFixture>, IDisposable
{
    private const string Novel = """
        ---
        title: Harbour Lights
        author: Sam Penn
        ---

        # Chapter One

        The **harbour** was quiet.

        * * *

        Morning came.

        # Chapter Two

        Rain.
        """;

    private readonly TestCurrentUser user = new();
    private readonly TempFolder storage = new();
    private readonly ServiceProvider services;

    public ImportExportServiceTests(LocalDbFixture database) => services = database.CreateServices(user, storage.Path);

    public void Dispose()
    {
        services.Dispose();
        storage.Dispose();
    }

    private async Task<T> Run<TService, T>(Func<TService, Task<T>> work, Guid? asUser = null) where TService : notnull
    {
        var previous = user.UserId;
        user.UserId = asUser ?? previous;
        try
        {
            using var scope = services.CreateScope();
            return await work(scope.ServiceProvider.GetRequiredService<TService>());
        }
        finally
        {
            user.UserId = previous;
        }
    }

    private static MemoryStream Utf8(string text) => new(Encoding.UTF8.GetBytes(text));

    private static string Shape(ManuscriptTree tree) =>
        string.Join(" | ", tree.Nodes.Select(n => $"{new string('-', n.Depth)}{n.NodeType}:{n.Title}"));

    [Fact]
    public async Task ImportingMarkdownCreatesAProjectWithItsChaptersScenesAndCounts()
    {
        var result = await Run<ImportService, ImportResult>(s => s.ImportAsNewProjectAsync(Utf8(Novel), "harbour.md"));
        Assert.Equal(4, result.Documents);
        Assert.Equal(7, result.Words);
        Assert.Empty(result.Warnings);

        var project = await Run<ProjectService, ProjectDetails>(s => s.GetAsync(result.ProjectId));
        Assert.Equal("Harbour Lights", project.Title);
        Assert.Equal("Sam Penn", project.Author);
        Assert.Equal(ProjectRole.Owner, project.Role);

        var tree = await Run<ManuscriptService, ManuscriptTree>(s => s.GetTreeAsync(result.ProjectId));
        Assert.Equal(
            "FrontMatter:Front Matter | Body:Manuscript | -Chapter:Chapter One | --Scene:Scene 1 | --Scene:Scene 2 | -Chapter:Chapter Two | BackMatter:Back Matter",
            Shape(tree));
        var firstScene = tree.Nodes.First(n => n.NodeType == ManuscriptNodeType.Scene);
        Assert.Equal(firstScene.Id, result.FirstDocumentId);
        Assert.Equal(4, firstScene.WordCount);

        var content = await Run<ManuscriptService, NodeContent>(s => s.GetContentAsync(firstScene.Id));
        Assert.Contains("\"bold\"", content.ContentJson);
    }

    [Fact]
    public async Task ImportingIntoAProjectAppendsToTheManuscriptAndNeedsEditRights()
    {
        var projectId = await Run<ProjectService, Guid>(s => s.CreateAsync(new ProjectInput { Title = "Existing" }));
        await Run<ImportService, ImportResult>(s => s.ImportIntoProjectAsync(projectId, Utf8("Chapter 9\n\nLate addition."), "extra.txt"));

        var tree = await Run<ManuscriptService, ManuscriptTree>(s => s.GetTreeAsync(projectId));
        var body = tree.ChildrenOf(tree.Section(ManuscriptNodeType.Body).Id).Select(n => n.Title).ToList();
        Assert.Equal(["Chapter 1", "Chapter 9"], body);
        Assert.Equal("Existing", (await Run<ProjectService, ProjectDetails>(s => s.GetAsync(projectId))).Title);

        var stranger = Guid.NewGuid();
        await Assert.ThrowsAsync<NotFoundException>(() =>
            Run<ImportService, ImportResult>(s => s.ImportIntoProjectAsync(projectId, Utf8("x"), "x.txt"), stranger));
    }

    [Fact]
    public async Task UnsupportedDamagedAndEmptyFilesAreRejectedWithoutCreatingAProject()
    {
        var before = await CountProjectsAsync();
        var unsupported = await Assert.ThrowsAsync<AppValidationException>(() =>
            Run<ImportService, ImportResult>(s => s.ImportAsNewProjectAsync(Utf8("x"), "picture.png")));
        Assert.Contains("can't be imported", unsupported.Message);

        var damaged = await Assert.ThrowsAsync<AppValidationException>(() =>
            Run<ImportService, ImportResult>(s => s.ImportAsNewProjectAsync(Utf8("not really a zip"), "book.docx")));
        Assert.Contains("couldn't be read", damaged.Message);

        await Assert.ThrowsAsync<AppValidationException>(() =>
            Run<ImportService, ImportResult>(s => s.ImportAsNewProjectAsync(new MemoryStream(), "empty.md")));
        Assert.Equal(before, await CountProjectsAsync());
    }

    [Fact]
    public async Task ScrivenerImportBringsResearchFilesAndLinkedDocumentNotes()
    {
        var zip = ImportFormatTests.ScrivenerZip("Isle", """
            <ScrivenerProject><Binder>
              <BinderItem UUID="D" Type="DraftFolder"><Children>
                <BinderItem UUID="C" Type="Folder"><Title>Landfall</Title><Children>
                  <BinderItem UUID="S" Type="Text"><Title>Beach</Title></BinderItem>
                </Children></BinderItem>
              </Children></BinderItem>
              <BinderItem UUID="R" Type="ResearchFolder"><Children>
                <BinderItem UUID="P" Type="PDF"><Title>Charts</Title></BinderItem>
                <BinderItem UUID="N" Type="Text"><Title>Birds</Title></BinderItem>
              </Children></BinderItem>
            </Binder></ScrivenerProject>
            """, new Dictionary<string, byte[]>
        {
            ["Files/Data/S/content.rtf"] = ImportFormatTests.Rtf("Sand everywhere."),
            ["Files/Data/S/notes.rtf"] = ImportFormatTests.Rtf("Remember the gulls."),
            ["Files/Data/P/content.pdf"] = "%PDF-1.4 chart"u8.ToArray(),
            ["Files/Data/N/content.rtf"] = ImportFormatTests.Rtf("Terns nest here."),
        });

        var result = await Run<ImportService, ImportResult>(s => s.ImportAsNewProjectAsync(zip, "Isle.zip"));
        Assert.Equal(3, result.ResearchItems);

        var research = await Run<ResearchService, IReadOnlyList<ResearchSummary>>(s => s.ListAsync(result.ProjectId));
        Assert.Equal(["Note:Birds", "Note:Notes: Beach", "Pdf:Charts"], research.Select(r => $"{r.Kind}:{r.Title}"));
        Assert.Equal("Charts.pdf", research.Single(r => r.Kind == ResearchKind.Pdf).FileName);
        Assert.Equal([result.FirstDocumentId!.Value], research.Single(r => r.Title == "Notes: Beach").NodeIds);
    }

    [Fact]
    public async Task CompileOrdersFrontMatterChaptersScenesAndBackMatter()
    {
        var projectId = (await Run<ImportService, ImportResult>(s => s.ImportAsNewProjectAsync(Utf8(Novel), "harbour.md"))).ProjectId;
        await AddDefaultPagesAsync(projectId);

        var compiled = await Run<ExportService, CompiledManuscript>(s => s.CompileAsync(projectId, new ExportOptions()));
        Assert.Equal(
            ["TitlePage:", "Heading2:Chapter One", "Text:", "SceneBreak:", "Text:", "Heading2:Chapter Two", "Text:", "Heading2:About the Author", "Text:"],
            compiled.Items.Select(i => $"{i.Kind}{(i.Kind == CompiledKind.Heading ? i.Level.ToString() : "")}:{(i.Kind == CompiledKind.Heading ? i.Title : "")}"));
        Assert.False(compiled.Items[0].PageBreakBefore);
        Assert.True(compiled.Items[1].PageBreakBefore);

        var titled = await Run<ExportService, CompiledManuscript>(s => s.CompileAsync(projectId,
            new ExportOptions { SceneTitles = true, IncludeFrontMatter = false, IncludeBackMatter = false, ChapterPageBreaks = false }));
        Assert.Equal(["Chapter One", "Scene 1", "Scene 2", "Chapter Two"],
            titled.Items.Where(i => i.Kind == CompiledKind.Heading).Select(i => i.Title));
        Assert.DoesNotContain(titled.Items, i => i.PageBreakBefore || i.Kind is CompiledKind.SceneBreak or CompiledKind.TitlePage);

        var tree = await Run<ManuscriptService, ManuscriptTree>(s => s.GetTreeAsync(projectId));
        var chapterTwo = tree.Nodes.Single(n => n.Title == "Chapter Two");
        var file = await Run<ExportService, ExportFile>(s => s.ExportAsync(projectId, new ExportOptions { Format = ExportFormat.Markdown, RootNodeId = chapterTwo.Id }));
        Assert.Equal("Harbour Lights - Chapter Two.md", file.FileName);
        var markdown = Encoding.UTF8.GetString(file.Content);
        Assert.Contains("## Chapter Two", markdown);
        Assert.DoesNotContain("Chapter One", markdown);
    }

    [Fact]
    public async Task EveryFormatExportsAndViewersMayExportButStrangersMayNot()
    {
        var projectId = (await Run<ImportService, ImportResult>(s => s.ImportAsNewProjectAsync(Utf8(Novel), "harbour.md"))).ProjectId;
        foreach (var format in Enum.GetValues<ExportFormat>())
        {
            var file = await Run<ExportService, ExportFile>(s => s.ExportAsync(projectId, new ExportOptions { Format = format }));
            Assert.StartsWith("Harbour Lights.", file.FileName);
            Assert.NotEmpty(file.Content);
        }

        var viewer = Guid.NewGuid();
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TomeFoundryDbContext>();
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = viewer, Role = ProjectRole.Viewer });
            (await db.Projects.SingleAsync(p => p.Id == projectId)).Visibility = ProjectVisibility.Shared;
            await db.SaveChangesAsync();
        }

        Assert.NotEmpty((await Run<ExportService, ExportFile>(s => s.ExportAsync(projectId, new ExportOptions()), viewer)).Content);
        await Assert.ThrowsAsync<NotFoundException>(() => Run<ExportService, ExportFile>(s => s.ExportAsync(projectId, new ExportOptions()), Guid.NewGuid()));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            Run<ImportService, ImportResult>(s => s.ImportIntoProjectAsync(projectId, Utf8("Chapter 1\n\nx"), "x.txt"), viewer));
    }

    private async Task<int> CountProjectsAsync()
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TomeFoundryDbContext>().Projects.IgnoreQueryFilters().CountAsync();
    }

    /// <summary>Adds an empty title page and a written About the Author page, like a project created in the app.</summary>
    private async Task AddDefaultPagesAsync(Guid projectId)
    {
        var tree = await Run<ManuscriptService, ManuscriptTree>(s => s.GetTreeAsync(projectId));
        await Run<ManuscriptService, Guid>(s => s.CreateAsync(projectId, ManuscriptNodeType.Page, tree.Section(ManuscriptNodeType.FrontMatter).Id, title: "Title Page"));
        await Run<ManuscriptService, Guid>(s => s.CreateAsync(projectId, ManuscriptNodeType.Page, tree.Section(ManuscriptNodeType.FrontMatter).Id, title: "Dedication"));
        var about = await Run<ManuscriptService, Guid>(s => s.CreateAsync(projectId, ManuscriptNodeType.Page, tree.Section(ManuscriptNodeType.BackMatter).Id, title: "About the Author"));
        await Run<ManuscriptService, SaveResult>(s => s.SaveContentAsync(about,
            new ContentUpdate("""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Sam sails."}]}]}""", "Sam sails.")));
    }
}
