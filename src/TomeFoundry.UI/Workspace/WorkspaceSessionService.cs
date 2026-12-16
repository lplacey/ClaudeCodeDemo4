using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TomeFoundry.Application.Preferences;
using TomeFoundry.Application.Workspace;

namespace TomeFoundry.UI.Workspace;

public enum WorkspaceChange
{
    Layout,
    Context,
    Projects,

    /// <summary>The current project's manuscript tree, titles, statuses or word counts changed.</summary>
    Manuscript,

    /// <summary>The current project's style sheet changed.</summary>
    Styles,

    /// <summary>The current project's research library or chapter/scene notes changed.</summary>
    Research,

    Preferences,

    /// <summary>A Story Bible entry was added, changed, stashed or removed.</summary>
    StoryBible,

    /// <summary>A comment was added, changed, resolved or removed.</summary>
    Comments,

    /// <summary>Goals or tasks changed.</summary>
    Goals,
}

/// <summary>A request to show a comment's passage in the writing view.</summary>
public sealed record CommentFocusRequest(Guid ProjectId, Guid NodeId, Guid CommentId);

/// <summary>
/// What the writer is working on: the project and, within it, the selected manuscript item.
/// Shared by the main window and every detached panel window.
/// </summary>
public sealed record EditorContext(Guid? ProjectId, string? ProjectTitle, int OpenRequest, Guid? NodeId = null, string? NodeTitle = null)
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
        var preferences = new EditorPreferences();
        try
        {
            using var scope = scopeFactory.CreateScope();
            json = await scope.ServiceProvider.GetRequiredService<WorkspaceLayoutStore>().LoadAsync(userId);
            preferences = await scope.ServiceProvider.GetRequiredService<PreferencesService>().GetAsync(userId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not load the workspace layout or preferences; using the defaults.");
        }

        return new WorkspaceSession(userId, WorkspaceLayoutModel.Deserialize(json, registry), registry, preferences, SaveAsync, SavePreferencesAsync);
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

    private async Task SavePreferencesAsync(Guid userId, EditorPreferences preferences)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            await scope.ServiceProvider.GetRequiredService<PreferencesService>().SaveAsync(userId, preferences);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not save preferences.");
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
    private readonly Func<Guid, EditorPreferences, Task> savePreferences;
    private readonly Timer saveTimer;
    private EditorPreferences preferences;
    private bool savePending;
    private bool frozen;

    internal WorkspaceSession(
        Guid userId, WorkspaceLayoutModel layout, PanelRegistry registry, EditorPreferences preferences,
        Func<Guid, string, Task> save, Func<Guid, EditorPreferences, Task> savePreferences)
    {
        UserId = userId;
        this.layout = layout;
        this.registry = registry;
        this.preferences = preferences;
        this.save = save;
        this.savePreferences = savePreferences;
        saveTimer = new Timer(_ => _ = SavePendingAsync(), null, Timeout.Infinite, Timeout.Infinite);
    }

    internal WorkspaceSession(Guid userId, WorkspaceLayoutModel layout, PanelRegistry registry, Func<Guid, string, Task> save)
        : this(userId, layout, registry, new EditorPreferences(), save, (_, _) => Task.CompletedTask)
    {
    }

    /// <summary>Raised on any thread; Blazor subscribers must marshal with InvokeAsync.</summary>
    public event Action<WorkspaceChange>? Changed;

    public Guid UserId { get; }

    public EditorContext Context { get; private set; } = EditorContext.Empty;

    /// <summary>A copy of the user's preferences.</summary>
    public EditorPreferences Preferences
    {
        get
        {
            lock (gate)
            {
                return preferences.Clone();
            }
        }
    }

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

    /// <summary>Selects a project. Selecting a different project clears the selected manuscript item.</summary>
    public void SelectProject(Guid? projectId, string? title, bool open = false)
    {
        lock (gate)
        {
            var sameProject = Context.ProjectId == projectId;
            Context = new EditorContext(
                projectId, title, open ? Context.OpenRequest + 1 : Context.OpenRequest,
                sameProject ? Context.NodeId : null, sameProject ? Context.NodeTitle : null);
        }

        Changed?.Invoke(WorkspaceChange.Context);
    }

    /// <summary>
    /// Selects a manuscript item. With <paramref name="open"/> the main window opens it in the editor; without it,
    /// panels just follow the selection (for example when the writer switches editor tabs).
    /// </summary>
    public void SelectNode(Guid projectId, Guid nodeId, string nodeTitle, bool open = false, string? projectTitle = null)
    {
        lock (gate)
        {
            var title = projectTitle ?? (Context.ProjectId == projectId ? Context.ProjectTitle : null);
            Context = new EditorContext(projectId, title, open ? Context.OpenRequest + 1 : Context.OpenRequest, nodeId, nodeTitle);
        }

        Changed?.Invoke(WorkspaceChange.Context);
    }

    public void NotifyProjectsChanged() => Changed?.Invoke(WorkspaceChange.Projects);

    public void NotifyManuscriptChanged() => Changed?.Invoke(WorkspaceChange.Manuscript);

    public void NotifyStylesChanged() => Changed?.Invoke(WorkspaceChange.Styles);

    public void NotifyResearchChanged() => Changed?.Invoke(WorkspaceChange.Research);

    public void NotifyStoryBibleChanged() => Changed?.Invoke(WorkspaceChange.StoryBible);

    public void NotifyCommentsChanged() => Changed?.Invoke(WorkspaceChange.Comments);

    public void NotifyGoalsChanged() => Changed?.Invoke(WorkspaceChange.Goals);

    /// <summary>Raised (on any thread) when a panel asks the writing view to show a comment's passage.</summary>
    public event Action<CommentFocusRequest>? CommentFocusRequested;

    /// <summary>The Comments panel (in any window) asks the main window to open the document and select the passage.</summary>
    public void RequestCommentFocus(Guid projectId, Guid nodeId, Guid commentId) =>
        CommentFocusRequested?.Invoke(new CommentFocusRequest(projectId, nodeId, commentId));

    /// <summary>The writing view tells the Comments panel which comment the writer clicked in the text.</summary>
    public event Action<Guid>? CommentClicked;

    public void NotifyCommentClicked(Guid commentId) => CommentClicked?.Invoke(commentId);

    /// <summary>Applies new preferences in every window and saves them.</summary>
    public async Task UpdatePreferencesAsync(EditorPreferences updated)
    {
        var normalized = updated.Clone().Normalize();
        lock (gate)
        {
            preferences = normalized;
        }

        Changed?.Invoke(WorkspaceChange.Preferences);
        await savePreferences(UserId, normalized.Clone());
    }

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
