using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TomeFoundry.Application.Workspace;
using TomeFoundry.UI.Workspace;

namespace TomeFoundry.Tests;

/// <summary>The shared per-user session that keeps the main window and detached panel windows in step.</summary>
public sealed class WorkspaceSessionTests : IClassFixture<LocalDbFixture>, IDisposable
{
    private readonly TestCurrentUser user = new();
    private readonly TempFolder storage = new();
    private readonly ServiceProvider services;

    public WorkspaceSessionTests(LocalDbFixture database) => services = database.CreateServices(user, storage.Path);

    public void Dispose()
    {
        services.Dispose();
        storage.Dispose();
    }

    private WorkspaceSessionService NewSessionService() =>
        new(services.GetRequiredService<IServiceScopeFactory>(), new PanelRegistry(), NullLogger<WorkspaceSessionService>.Instance);

    [Fact]
    public async Task EveryWindowOfAUserSharesOneSessionAndSeesChanges()
    {
        var sessions = NewSessionService();
        var mainWindow = await sessions.GetAsync(user.UserId);
        var panelWindow = await sessions.GetAsync(user.UserId);
        Assert.Same(mainWindow, panelWindow);

        var changes = new List<WorkspaceChange>();
        panelWindow.Changed += changes.Add;

        mainWindow.SelectProject(Guid.NewGuid(), "Chosen", open: true);
        Assert.True(mainWindow.Update(l => l.Move("characters", PanelDock.Right, 0)));
        Assert.False(mainWindow.Update(l => l.Move("characters", PanelDock.Right, 0)));

        Assert.Equal([WorkspaceChange.Context, WorkspaceChange.Layout], changes);
        Assert.Equal("Chosen", panelWindow.Context.ProjectTitle);
        Assert.Equal(1, panelWindow.Context.OpenRequest);
        Assert.Equal(PanelDock.Right, panelWindow.Snapshot().Find("characters")!.Dock);
        Assert.NotSame(mainWindow.Snapshot(), mainWindow.Snapshot());
    }

    [Fact]
    public async Task LayoutIsSavedAndRestoredAcrossRestarts()
    {
        var first = NewSessionService();
        var session = await first.GetAsync(user.UserId);
        session.Update(l => l.Move("locations", PanelDock.Right, 0));
        session.Update(l => l.SetSidebarMode(PanelDock.Left, SidebarMode.SlideOut));
        session.Update(l => l.Detach("notes", new WindowBounds(10, 20, 400, 500)));
        await first.SuspendPersistenceAsync();

        // Changes after suspension (e.g. windows closing during shutdown) are not persisted.
        session.Update(l => l.Redock("notes"));
        await first.DisposeAsync();

        var restarted = NewSessionService();
        var restored = (await restarted.GetAsync(user.UserId)).Snapshot();
        Assert.Equal(PanelDock.Right, restored.Find("locations")!.Dock);
        Assert.Equal(SidebarMode.SlideOut, restored.Left.Mode);
        Assert.Equal(PanelDock.Detached, restored.Find("notes")!.Dock);
        Assert.Equal(new WindowBounds(10, 20, 400, 500), restored.Find("notes")!.Bounds);
    }

    [Fact]
    public async Task DebouncedSaveHappensWithoutExplicitFlush()
    {
        var sessions = NewSessionService();
        var session = await sessions.GetAsync(user.UserId);
        session.Update(l => l.SetSidebarWidth(PanelDock.Right, 412));

        string? saved = null;
        for (var i = 0; i < 40 && saved?.Contains("412") != true; i++)
        {
            await Task.Delay(100);
            using var scope = services.CreateScope();
            saved = await scope.ServiceProvider.GetRequiredService<WorkspaceLayoutStore>().LoadAsync(user.UserId);
        }

        Assert.Contains("412", saved);
    }
}
