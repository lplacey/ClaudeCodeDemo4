using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TomeFoundry.Application;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Application.Media;
using TomeFoundry.Application.Projects;
using TomeFoundry.Application.Research;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Projects;
using TomeFoundry.Domain.Research;
using TomeFoundry.Infrastructure.Persistence;

namespace TomeFoundry.Tests;

/// <summary>The research library and chapter/scene notes, against LocalDB with the real migrations.</summary>
public sealed class ResearchServiceTests : IClassFixture<LocalDbFixture>, IDisposable
{
    private readonly TestCurrentUser user = new();
    private readonly TempFolder storage = new();
    private readonly ServiceProvider services;

    public ResearchServiceTests(LocalDbFixture database) => services = database.CreateServices(user, storage.Path);

    public void Dispose()
    {
        services.Dispose();
        storage.Dispose();
    }

    private async Task<T> Run<T>(Func<ResearchService, Task<T>> work, Guid? asUser = null)
    {
        var previous = user.UserId;
        user.UserId = asUser ?? previous;
        try
        {
            using var scope = services.CreateScope();
            return await work(scope.ServiceProvider.GetRequiredService<ResearchService>());
        }
        finally
        {
            user.UserId = previous;
        }
    }

    private Task Run(Func<ResearchService, Task> work, Guid? asUser = null) => Run(async s => { await work(s); return 0; }, asUser);

    private async Task<(Guid Project, Guid Chapter, Guid Scene)> NewProjectAsync()
    {
        using var scope = services.CreateScope();
        var projectId = await scope.ServiceProvider.GetRequiredService<ProjectService>().CreateAsync(new ProjectInput { Title = "Research" });
        var tree = await scope.ServiceProvider.GetRequiredService<ManuscriptService>().GetTreeAsync(projectId);
        return (projectId, tree.Nodes.First(n => n.NodeType == ManuscriptNodeType.Chapter).Id, tree.Nodes.First(n => n.NodeType == ManuscriptNodeType.Scene).Id);
    }

    private static ContentUpdate Notes(string text) =>
        new($$"""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"{{text}}"}]}]}""", text);

    [Fact]
    public async Task NotesLinksAndFilesAreCreatedListedAndFilteredByManuscriptItem()
    {
        var (projectId, chapter, scene) = await NewProjectAsync();
        var sceneNote = await Run(s => s.CreateNoteAsync(projectId, nodeId: scene));
        var link = await Run(s => s.CreateLinkAsync(projectId, "example.com/tides", nodeId: chapter));
        var pdf = await Run(s => s.UploadAsync(projectId, new MemoryStream("%PDF-1.7 body"u8.ToArray()), "Tide Tables.pdf"));
        var image = await Run(s => s.UploadAsync(projectId, new MemoryStream([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1]), "map.png"));
        var file = await Run(s => s.UploadAsync(projectId, new MemoryStream("<html>"u8.ToArray()), "page.html"));
        await Run(s => s.SaveContentAsync(sceneNote, Notes("The ferry leaves at six.")));

        var all = await Run(s => s.ListAsync(projectId));
        Assert.Equal(
            ["Note:Note: Scene 1", "Link:example.com", "Image:map", "File:page", "Pdf:Tide Tables"],
            all.Select(r => $"{r.Kind}:{r.Title}"));
        Assert.Equal("https://example.com/tides", all.Single(r => r.Id == link).Url);
        Assert.Equal("The ferry leaves at six.", all.Single(r => r.Id == sceneNote).Preview);
        Assert.Equal("Tide Tables.pdf", all.Single(r => r.Id == pdf).FileName);

        Assert.Equal([sceneNote], (await Run(s => s.ListAsync(projectId, scene))).Select(r => r.Id));
        await Run(s => s.AttachAsync(pdf, scene));
        await Run(s => s.AttachAsync(pdf, scene)); // linking twice does nothing
        Assert.Equal([sceneNote, pdf], (await Run(s => s.ListAsync(projectId, scene))).Select(r => r.Id));
        await Run(s => s.DetachAsync(pdf, scene));
        Assert.Equal([sceneNote], (await Run(s => s.ListAsync(projectId, scene))).Select(r => r.Id));

        var details = await Run(s => s.GetAsync(file));
        Assert.Equal(MediaService.OctetStream, details.ContentType);
        Assert.Equal(ResearchKind.File, details.Kind);

        using var scope = services.CreateScope();
        var media = scope.ServiceProvider.GetRequiredService<MediaService>();
        await using var opened = (await media.OpenAsync(all.Single(r => r.Id == image).MediaId!.Value))!.Content;
        Assert.True(opened.Length > 0);
        Assert.False((await media.OpenAsync(details.MediaId!.Value))!.CanShowInline);
    }

    [Fact]
    public async Task RenamingEditingLinksAndDeletingWork()
    {
        var (projectId, _, scene) = await NewProjectAsync();
        var link = await Run(s => s.CreateLinkAsync(projectId, "https://a.example/x", "Atlas"));
        await Run(s => s.RenameAsync(link, "  World atlas  "));
        await Run(s => s.SetUrlAsync(link, "http://b.example/y"));
        var details = await Run(s => s.GetAsync(link));
        Assert.Equal(("World atlas", "http://b.example/y"), (details.Title, details.Url));

        await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.CreateLinkAsync(projectId, "javascript:alert(1)")));
        await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.CreateLinkAsync(projectId, "ftp://files.example/")));
        await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.RenameAsync(link, " ")));
        await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.SaveContentAsync(link, new ContentUpdate("[]", ""))));

        var pdf = await Run(s => s.UploadAsync(projectId, new MemoryStream("%PDF-1.7"u8.ToArray()), "doomed.pdf", scene));
        var mediaId = (await Run(s => s.GetAsync(pdf))).MediaId!.Value;
        await Run(s => s.DeleteAsync(pdf));
        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.GetAsync(pdf)));
        Assert.Empty(await Run(s => s.ListAsync(projectId, scene)));

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TomeFoundryDbContext>();
        Assert.True(await db.ResearchLinks.IgnoreQueryFilters().AnyAsync(l => l.ResearchItemId == pdf && l.IsDeleted));
        Assert.Null(await scope.ServiceProvider.GetRequiredService<MediaService>().OpenAsync(mediaId));
    }

    [Fact]
    public async Task LinksToDeletedManuscriptItemsDisappear()
    {
        var (projectId, chapter, scene) = await NewProjectAsync();
        var note = await Run(s => s.CreateNoteAsync(projectId, "Shared", scene));
        await Run(s => s.AttachAsync(note, chapter));
        using (var scope = services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ManuscriptService>().DeleteAsync(scene);
        }

        Assert.Equal([chapter], (await Run(s => s.GetAsync(note))).NodeIds);
        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.AttachAsync(note, scene)));
    }

    [Fact]
    public async Task OnlyMembersSeeResearchAndViewersCannotChangeIt()
    {
        var (projectId, _, scene) = await NewProjectAsync();
        var (otherProject, _, otherScene) = await NewProjectAsync();
        var note = await Run(s => s.CreateNoteAsync(projectId, "Secret"));
        var viewer = Guid.NewGuid();
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TomeFoundryDbContext>();
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = viewer, Role = ProjectRole.Viewer });
            (await db.Projects.SingleAsync(p => p.Id == projectId)).Visibility = ProjectVisibility.Shared;
            await db.SaveChangesAsync();
        }

        var stranger = Guid.NewGuid();
        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.ListAsync(projectId), stranger));
        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.GetAsync(note), stranger));
        Assert.Single(await Run(s => s.ListAsync(projectId), viewer));
        await Assert.ThrowsAsync<ForbiddenException>(() => Run(s => s.SaveContentAsync(note, Notes("hijack")), viewer));
        await Assert.ThrowsAsync<ForbiddenException>(() => Run(s => s.CreateNoteAsync(projectId, "x"), viewer));
        await Assert.ThrowsAsync<ForbiddenException>(() => Run(s => s.DeleteAsync(note), viewer));

        // A scene from another project can't be linked or used as a target.
        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.AttachAsync(note, otherScene)));
        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.CreateNoteAsync(otherProject, nodeId: scene)));
    }
}
