using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TomeFoundry.Application.Workspace;

namespace TomeFoundry.UI.Workspace;

public enum WorkspaceChange
{
    Layout,
    Context,
    Projects,
}

/// <summary>What the writer is working on. Shared by the main window and every detached panel window.</summary>
public sealed record EditorContext(Guid? ProjectId, string? ProjectTitle, int OpenRequest)
{
    public static readonly EditorContext Empty = new(null, null, 0);
}

/// <summary>
/// Holds one <see cref="WorkspaceSession"/> per user, shared by all of that user's Blazor circuits
/// (each browser or WebView2 window is its own circuit). Works for the desktop and a single cloud instance;
/// scaling the cloud edition out needs a backplane (Phase 3).
/// </summary>
public sealed class WorkspaceSessionService(IServiceScopeFactory scopeFactory, PanelRegistry registry, ILogger<WorkspaceSessionService> logger)
    : IAsyncDisposable
{
    private readonly ConcurrentDictionary<Guid, Lazy<Task<WorkspaceSession>>> sessions = new();

    public Task<WorkspaceSession> GetAsync(Guid userId) =>
        sessions.GetOrAdd(userId, id => new Lazy<Task<WorkspaceSession>>(() => LoadAsync(id))).Value;

    /// <summary>
    /// Saves pending layouts and stops persisting further changes. The desktop host calls this before it closes
    /// detached windows on exit, so they reopen on the next launch instead of being re-docked.
    /// </summary>
    public async Task SuspendPersistenceAsync()
    {
        foreach (var lazy in sessions.Values)
        {
            if (lazy.IsValueCreated && lazy.Value.IsCompletedSuccessfully)
            {
                await lazy.Value.Result.FlushAndFreezeAsync();
            }
        }
    }

    public async ValueTask DisposeAsync() => await SuspendPersistenceAsync();

    private async Task<WorkspaceSession> LoadAsync(Guid userId)
    {
        string? json = null;
        try
        {
            using var scope = scopeFactory.CreateScope();
            json = await scope.ServiceProvider.GetRequiredService<WorkspaceLayoutStore>().LoadAsync(userId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not load the workspace layout; using the default.");
        }

        return new WorkspaceSession(userId, WorkspaceLayoutModel.Deserialize(json, registry), registry, SaveAsync);
    }

    private async Task SaveAsync(Guid userId, string json)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            await scope.ServiceProvider.GetRequiredService<WorkspaceLayoutStore>().SaveAsync(userId, json);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not save the workspace layout.");
        }
    }
}

public sealed class WorkspaceSession
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(1);

    private readonly object gate = new();
    private readonly WorkspaceLayoutModel layout;
    private readonly PanelRegistry registry;
    private readonly Func<Guid, string, Task> save;
    private readonly Timer saveTimer;
    private bool savePending;
    private bool frozen;

    internal WorkspaceSession(Guid userId, WorkspaceLayoutModel layout, PanelRegistry registry, Func<Guid, string, Task> save)
    {
        UserId = userId;
        this.layout = layout;
        this.registry = registry;
        this.save = save;
        saveTimer = new Timer(_ => _ = SavePendingAsync(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Raised on any thread; Blazor subscribers must marshal with InvokeAsync.</summary>
    public event Action<WorkspaceChange>? Changed;

    public Guid UserId { get; }

    public EditorContext Context { get; private set; } = EditorContext.Empty;

    /// <summary>A copy of the current layout that callers can render without holding the lock.</summary>
    public WorkspaceLayoutModel Snapshot()
    {
        lock (gate)
        {
            return layout.Clone(registry);
        }
    }

    /// <summary>Applies a change; if it changed anything, notifies every window and schedules a debounced save.</summary>
    public bool Update(Func<WorkspaceLayoutModel, bool> change)
    {
        bool changed;
        lock (gate)
        {
            changed = change(layout);
            if (changed && !frozen)
            {
                savePending = true;
                saveTimer.Change(SaveDelay, Timeout.InfiniteTimeSpan);
            }
        }

        if (changed)
        {
            Changed?.Invoke(WorkspaceChange.Layout);
        }

        return changed;
    }

    public void SelectProject(Guid? projectId, string? title, bool open = false)
    {
        lock (gate)
        {
            Context = new EditorContext(projectId, title, open ? Context.OpenRequest + 1 : Context.OpenRequest);
        }

        Changed?.Invoke(WorkspaceChange.Context);
    }

    public void NotifyProjectsChanged() => Changed?.Invoke(WorkspaceChange.Projects);

    internal async Task FlushAndFreezeAsync()
    {
        lock (gate)
        {
            frozen = true;
            saveTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        await SavePendingAsync(force: true);
    }

    private async Task SavePendingAsync(bool force = false)
    {
        string json;
        lock (gate)
        {
            if (!savePending || (frozen && !force))
            {
                return;
            }

            savePending = false;
            json = layout.Serialize();
        }

        await save(UserId, json);
    }
}
