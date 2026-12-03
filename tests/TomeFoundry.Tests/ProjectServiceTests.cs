using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TomeFoundry.Application;
using TomeFoundry.Application.Media;
using TomeFoundry.Application.Projects;
using TomeFoundry.Domain.Projects;
using TomeFoundry.Infrastructure.Persistence;

namespace TomeFoundry.Tests;

/// <summary>Integration tests against a real LocalDB database with the real migrations, file store and search index.</summary>
public sealed class ProjectServiceTests : IClassFixture<LocalDbFixture>, IDisposable
{
    private static readonly byte[] TinyPng =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
        0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41, 0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
        0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
        0x42, 0x60, 0x82,
    ];

    private readonly TestCurrentUser user = new();
    private readonly TempFolder storage = new();
    private readonly ServiceProvider services;

    public ProjectServiceTests(LocalDbFixture database) => services = database.CreateServices(user, storage.Path);

    public void Dispose()
    {
        services.Dispose();
        storage.Dispose();
    }

    private async Task<T> As<T>(Guid userId, Func<ProjectService, Task<T>> work)
    {
        var previous = user.UserId;
        user.UserId = userId;
        try
        {
            using var scope = services.CreateScope();
            return await work(scope.ServiceProvider.GetRequiredService<ProjectService>());
        }
        finally
        {
            user.UserId = previous;
        }
    }

    private Task<T> Run<T>(Func<ProjectService, Task<T>> work) => As(user.UserId, work);

    private Task Run(Func<ProjectService, Task> work) => As(user.UserId, async s => { await work(s); return 0; });

    private async Task AddMemberAsync(Guid projectId, Guid userId, ProjectRole role, ProjectVisibility visibility)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TomeFoundryDbContext>();
        db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = userId, Role = role });
        var project = await db.Projects.FirstAsync(p => p.Id == projectId);
        project.Visibility = visibility;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task CreateMakesTheCreatorOwnerAndStampsAuditFields()
    {
        var id = await Run(s => s.CreateAsync(new ProjectInput { Title = "  The Lighthouse  ", Genre = "Mystery" }));

        var details = await Run(s => s.GetAsync(id));
        Assert.Equal("The Lighthouse", details.Title);
        Assert.Equal(ProjectRole.Owner, details.Role);
        Assert.Equal(ProjectVisibility.Private, details.Visibility);
        Assert.NotEmpty(details.RowVersion);

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TomeFoundryDbContext>();
        var project = await db.Projects.SingleAsync(p => p.Id == id);
        Assert.Equal(user.UserId, project.OwnerId);
        Assert.True(project.CreatedUtc > DateTimeOffset.UtcNow.AddMinutes(-1));
        var member = await db.ProjectMembers.SingleAsync(m => m.ProjectId == id);
        Assert.Equal((user.UserId, ProjectRole.Owner), (member.UserId, member.Role));
    }

    [Fact]
    public async Task ListShowsOnlyAccessibleProjectsWithFavoritesFirst()
    {
        var plain = await Run(s => s.CreateAsync(new ProjectInput { Title = "Plain" }));
        var favorite = await Run(s => s.CreateAsync(new ProjectInput { Title = "Favorite", IsFavorite = true }));
        var archived = await Run(s => s.CreateAsync(new ProjectInput { Title = "Old", IsArchived = true }));
        var someoneElses = await As(Guid.NewGuid(), s => s.CreateAsync(new ProjectInput { Title = "Not mine" }));

        var list = await Run(s => s.ListAsync());
        Assert.Equal(favorite, list[0].Id);
        Assert.Contains(list, p => p.Id == plain);
        Assert.DoesNotContain(list, p => p.Id == archived);
        Assert.DoesNotContain(list, p => p.Id == someoneElses);

        Assert.Contains(await Run(s => s.ListAsync(includeArchived: true)), p => p.Id == archived);
    }

    [Fact]
    public async Task SearchUsesTheIndexAndRespectsAccess()
    {
        var mine = await Run(s => s.CreateAsync(new ProjectInput { Title = "Harbour Lights", Description = "A smuggling saga" }));
        await As(Guid.NewGuid(), s => s.CreateAsync(new ProjectInput { Title = "Harbour Ghosts" }));

        var results = await Run(s => s.ListAsync("harbour"));
        Assert.Equal(mine, Assert.Single(results).Id);
        Assert.Equal(mine, Assert.Single(await Run(s => s.ListAsync("smuggl"))).Id);
    }

    [Fact]
    public async Task UpdateDetectsConcurrentChanges()
    {
        var id = await Run(s => s.CreateAsync(new ProjectInput { Title = "Draft" }));
        var original = await Run(s => s.GetAsync(id));

        await Run(s => s.UpdateAsync(id, new ProjectInput { Title = "First edit" }, original.RowVersion));
        await Assert.ThrowsAsync<ConcurrencyException>(() =>
            Run(s => s.UpdateAsync(id, new ProjectInput { Title = "Stale edit" }, original.RowVersion)));

        Assert.Equal("First edit", (await Run(s => s.GetAsync(id))).Title);
    }

    [Fact]
    public async Task ValidationRejectsMissingTitle() =>
        await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.CreateAsync(new ProjectInput { Title = "   " })));

    [Fact]
    public async Task DeleteIsSoftAndHidesTheProject()
    {
        var id = await Run(s => s.CreateAsync(new ProjectInput { Title = "Doomed" }));
        await Run(s => s.DeleteAsync(id));

        await Assert.ThrowsAsync<NotFoundException>(() => Run(s => s.GetAsync(id)));
        Assert.DoesNotContain(await Run(s => s.ListAsync(includeArchived: true)), p => p.Id == id);

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TomeFoundryDbContext>();
        var row = await db.Projects.IgnoreQueryFilters().SingleAsync(p => p.Id == id);
        Assert.True(row.IsDeleted);
    }

    [Fact]
    public async Task NonMembersCannotSeeOrChangeAProject()
    {
        var id = await Run(s => s.CreateAsync(new ProjectInput { Title = "Private" }));
        var stranger = Guid.NewGuid();

        await Assert.ThrowsAsync<NotFoundException>(() => As(stranger, s => s.GetAsync(id)));
        await Assert.ThrowsAsync<NotFoundException>(() => As(stranger, async s => { await s.DeleteAsync(id); return 0; }));
    }

    [Fact]
    public async Task RolesAreEnforcedInTheServiceLayer()
    {
        var id = await Run(s => s.CreateAsync(new ProjectInput { Title = "Shared book" }));
        var viewer = Guid.NewGuid();
        var editor = Guid.NewGuid();
        await AddMemberAsync(id, viewer, ProjectRole.Viewer, ProjectVisibility.Shared);
        await AddMemberAsync(id, editor, ProjectRole.Editor, ProjectVisibility.Shared);

        var asViewer = await As(viewer, s => s.GetAsync(id));
        Assert.Equal(ProjectRole.Viewer, asViewer.Role);
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            As(viewer, async s => { await s.UpdateAsync(id, new ProjectInput { Title = "Hijacked" }, asViewer.RowVersion); return 0; }));

        var asEditor = await As(editor, s => s.GetAsync(id));
        await As(editor, async s => { await s.UpdateAsync(id, new ProjectInput { Title = "Edited" }, asEditor.RowVersion); return 0; });
        await Assert.ThrowsAsync<ForbiddenException>(() => As(editor, async s => { await s.DeleteAsync(id); return 0; }));
    }

    [Fact]
    public async Task MakingAProjectPrivateSuspendsOtherMembers()
    {
        var id = await Run(s => s.CreateAsync(new ProjectInput { Title = "Was shared" }));
        var viewer = Guid.NewGuid();
        await AddMemberAsync(id, viewer, ProjectRole.Viewer, ProjectVisibility.Shared);
        Assert.Single(await As(viewer, s => s.ListAsync()));

        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TomeFoundryDbContext>();
            (await db.Projects.FirstAsync(p => p.Id == id)).Visibility = ProjectVisibility.Private;
            await db.SaveChangesAsync();
        }

        Assert.Empty(await As(viewer, s => s.ListAsync()));
        await Assert.ThrowsAsync<NotFoundException>(() => As(viewer, s => s.GetAsync(id)));
    }

    [Fact]
    public async Task CoverUploadStoresFileAndServesItOnlyToMembers()
    {
        var id = await Run(s => s.CreateAsync(new ProjectInput { Title = "With cover" }));
        var mediaId = await Run(s => s.SetCoverAsync(id, new MemoryStream(TinyPng), "cover.png"));

        Assert.Equal(mediaId, (await Run(s => s.GetAsync(id))).CoverMediaId);
        Assert.Single(Directory.GetFiles(Path.Combine(storage.Path, "media"), "*.png", SearchOption.AllDirectories));

        using (var scope = services.CreateScope())
        {
            var media = scope.ServiceProvider.GetRequiredService<MediaService>();
            var content = await media.OpenAsync(mediaId);
            Assert.NotNull(content);
            Assert.Equal("image/png", content!.ContentType);
            await content.Content.DisposeAsync();
        }

        user.UserId = Guid.NewGuid();
        using (var scope = services.CreateScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<MediaService>().OpenAsync(mediaId));
        }
    }

    [Fact]
    public async Task ReplacingTheCoverRemovesTheOldFile()
    {
        var id = await Run(s => s.CreateAsync(new ProjectInput { Title = "Two covers" }));
        await Run(s => s.SetCoverAsync(id, new MemoryStream(TinyPng), "one.png"));
        await Run(s => s.SetCoverAsync(id, new MemoryStream(TinyPng), "two.png"));

        Assert.Single(Directory.GetFiles(Path.Combine(storage.Path, "media"), "*.png", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CoverUploadRejectsNonImagesAndOversizedFiles()
    {
        var id = await Run(s => s.CreateAsync(new ProjectInput { Title = "Strict" }));

        await Assert.ThrowsAsync<AppValidationException>(() =>
            Run(s => s.SetCoverAsync(id, new MemoryStream("<svg onload=alert(1)>"u8.ToArray()), "evil.png")));

        // The test configuration limits uploads to 1 KB.
        var big = TinyPng.Concat(new byte[2048]).ToArray();
        await Assert.ThrowsAsync<AppValidationException>(() => Run(s => s.SetCoverAsync(id, new MemoryStream(big), "big.png")));
    }
}
