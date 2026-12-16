using System.Text.Json;
using System.Text.Json.Serialization;

namespace TomeFoundry.UI.Workspace;

public enum SidebarMode
{
    /// <summary>Docked; the sidebar takes space from the editor.</summary>
    Pinned,

    /// <summary>Unpinned: an icon rail; the full sidebar slides out over it on hover and slides back when the pointer leaves.</summary>
    SlideOut,

    /// <summary>Retired mode, kept only so saved layouts still load; <see cref="WorkspaceLayoutModel.Normalize"/> turns it into <see cref="SlideOut"/>.</summary>
    Collapsed,
}

public sealed record WindowBounds(int X, int Y, int Width, int Height);

/// <summary>The manuscript views (catalog 3.21); the tree itself is the Chapters panel.</summary>
public enum ManuscriptView
{
    Document,

    /// <summary>A hierarchical outline with titles, statuses and summaries (catalog 4.1).</summary>
    Outline,

    /// <summary>Chapters and scenes as index cards (catalog 4.3).</summary>
    Corkboard,
}

/// <summary>What the second pane shows beside the manuscript.</summary>
public enum ReferenceKind
{
    Research,
    StoryElement,
}

public enum WritingMode
{
    /// <summary>Hides the top bar and tabs and turns both sidebars into slide-outs (catalog 2.4, 15.16).</summary>
    DistractionFree,

    /// <summary>Keeps the line being written in the middle of the window (catalog 2.6).</summary>
    Typewriter,

    /// <summary>Shows text on printed-size pages (catalog 2.34).</summary>
    PageView,
}

/// <summary>Writing modes, shared by every project. Full screen (2.5) is not saved: browsers only allow it on a click or key press.</summary>
public sealed class WritingModes
{
    public bool DistractionFree { get; set; }

    public bool Typewriter { get; set; }

    public bool PageView { get; set; }

    public bool IsOn(WritingMode mode) => mode switch
    {
        WritingMode.DistractionFree => DistractionFree,
        WritingMode.Typewriter => Typewriter,
        _ => PageView,
    };
}

public sealed class SidebarSettings
{
    public const int MinWidth = 200;
    public const int MaxWidth = 560;

    public SidebarMode Mode { get; set; } = SidebarMode.Pinned;

    public int Width { get; set; } = 300;
}

/// <summary>
/// The editor layout for one project: open documents (tabs), the active one, an optional second document shown
/// side by side (split screen, catalog 2.19), and an optional continuous view of a section (catalog 2.21).
/// </summary>
public sealed class ProjectEditorState
{
    public const int MaxOpenDocuments = 12;

    public List<Guid> Open { get; set; } = [];

    public Guid? Active { get; set; }

    public bool Split { get; set; }

    public Guid? Secondary { get; set; }

    /// <summary>When set, the main pane shows this item and everything beneath it as one continuous document.</summary>
    public Guid? Continuous { get; set; }

    /// <summary>
    /// A research item shown in the second pane instead of a document (side-by-side reference, catalog 2.20, 7.18).
    /// </summary>
    public Guid? Reference { get; set; }

    /// <summary>What <see cref="Reference"/> is: a research item or a Story Bible entry.</summary>
    public ReferenceKind ReferenceKind { get; set; }

    /// <summary>How the main pane shows the manuscript (catalog 3.21): the document, an outline or a corkboard.</summary>
    public ManuscriptView View { get; set; }

    /// <summary>The item whose children the corkboard shows; null for the manuscript as a whole.</summary>
    public Guid? CorkboardRoot { get; set; }

    public bool SetView(ManuscriptView view)
    {
        var before = Fingerprint();
        View = view;
        return before != Fingerprint();
    }

    public bool SetCorkboardRoot(Guid? nodeId)
    {
        var before = Fingerprint();
        CorkboardRoot = nodeId;
        return before != Fingerprint();
    }

    /// <summary>Opens a document as a tab and makes it the active (or the split pane's) document.</summary>
    public bool OpenDocument(Guid nodeId, bool inSecondary = false)
    {
        var before = Fingerprint();
        if (!Open.Contains(nodeId))
        {
            Open.Add(nodeId);
        }

        if (inSecondary && Split)
        {
            Secondary = nodeId;
            Reference = null;
            if (Active == nodeId)
            {
                Active = Open.FirstOrDefault(id => id != nodeId) is var other && other != Guid.Empty ? other : null;
            }
        }
        else
        {
            Active = nodeId;
            Continuous = null;
            if (Secondary == nodeId)
            {
                Secondary = null;
            }
        }

        Normalize();
        return before != Fingerprint();
    }

    public bool CloseDocument(Guid nodeId)
    {
        var before = Fingerprint();
        var index = Open.IndexOf(nodeId);
        if (index < 0)
        {
            return false;
        }

        Open.RemoveAt(index);
        if (Active == nodeId)
        {
            Active = Open.Count == 0 ? null : Open[Math.Min(index, Open.Count - 1)];
        }

        if (Secondary == nodeId)
        {
            Secondary = null;
        }

        Normalize();
        return before != Fingerprint();
    }

    public bool SetSplit(bool split)
    {
        var before = Fingerprint();
        Split = split;
        Normalize();
        return before != Fingerprint();
    }

    /// <summary>Shows a research item or Story Bible entry beside the main document, turning split screen on.</summary>
    public bool ShowReference(Guid id, ReferenceKind kind = ReferenceKind.Research)
    {
        var before = Fingerprint();
        Split = true;
        Reference = id;
        ReferenceKind = kind;
        Secondary = null;
        Normalize();
        return before != Fingerprint();
    }

    public bool CloseReference()
    {
        var before = Fingerprint();
        Reference = null;
        return before != Fingerprint();
    }

    public bool SetContinuous(Guid? nodeId)
    {
        var before = Fingerprint();
        Continuous = nodeId;
        return before != Fingerprint();
    }

    /// <summary>Drops documents that no longer exist (deleted or merged away).</summary>
    public bool Prune(IReadOnlySet<Guid> existing)
    {
        var before = Fingerprint();
        Open.RemoveAll(id => !existing.Contains(id));
        if (Active is { } a && !existing.Contains(a))
        {
            Active = Open.FirstOrDefault() is var first && first != Guid.Empty ? first : null;
        }

        if (Secondary is { } s && !existing.Contains(s))
        {
            Secondary = null;
        }

        if (Continuous is { } c && !existing.Contains(c))
        {
            Continuous = null;
        }

        if (CorkboardRoot is { } root && !existing.Contains(root))
        {
            CorkboardRoot = null;
        }

        Normalize();
        return before != Fingerprint();
    }

    internal void Normalize()
    {
        Open = (Open ?? []).Distinct().ToList();
        while (Open.Count > MaxOpenDocuments)
        {
            var drop = Open.First(id => id != Active && id != Secondary);
            Open.Remove(drop);
        }

        if (Active is { } a && !Open.Contains(a))
        {
            Open.Add(a);
        }

        if (!Split)
        {
            Secondary = null;
            Reference = null;
        }
        else if (Secondary is { } s && !Open.Contains(s))
        {
            Open.Add(s);
        }

        if (Secondary is not null && Secondary == Active)
        {
            Secondary = null;
        }
    }

    private string Fingerprint() => $"{string.Join(',', Open)}|{Active}|{Split}|{Secondary}|{Continuous}|{Reference}|{ReferenceKind}|{View}|{CorkboardRoot}";
}

public sealed class PanelPlacement
{
    public string PanelId { get; set; } = "";

    public PanelDock Dock { get; set; }

    public int Order { get; set; }

    public bool Collapsed { get; set; }

    /// <summary>Where a detached panel returns to when its window closes.</summary>
    public PanelDock LastDock { get; set; }

    public int LastOrder { get; set; }

    /// <summary>Last known window position and size while detached.</summary>
    public WindowBounds? Bounds { get; set; }
}

/// <summary>
/// The persisted workspace layout: sidebar modes and widths, and where each panel lives.
/// Pure state with no I/O so it can be unit tested; <see cref="WorkspaceSession"/> handles locking and persistence.
/// </summary>
public sealed class WorkspaceLayoutModel
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public int Version { get; set; } = 1;

    public SidebarSettings Left { get; set; } = new();

    public SidebarSettings Right { get; set; } = new();

    public List<PanelPlacement> Panels { get; set; } = [];

    public WritingModes Writing { get; set; } = new();

    /// <summary>Open documents and editor layout per project, keyed by project id.</summary>
    public Dictionary<Guid, ProjectEditorState> Editors { get; set; } = [];

    public static WorkspaceLayoutModel CreateDefault(PanelRegistry registry)
    {
        var model = new WorkspaceLayoutModel();
        model.Normalize(registry);
        return model;
    }

    public static WorkspaceLayoutModel Deserialize(string? json, PanelRegistry registry)
    {
        WorkspaceLayoutModel? model = null;
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                model = JsonSerializer.Deserialize<WorkspaceLayoutModel>(json, JsonOptions);
            }
            catch (JsonException)
            {
                // A corrupt or incompatible layout falls back to the default rather than breaking the workspace.
            }
        }

        model ??= new WorkspaceLayoutModel();
        model.Normalize(registry);
        return model;
    }

    public string Serialize() => JsonSerializer.Serialize(this, JsonOptions);

    public WorkspaceLayoutModel Clone(PanelRegistry registry) => Deserialize(Serialize(), registry);

    /// <summary>The editor state for a project, created on first use.</summary>
    public ProjectEditorState EditorState(Guid projectId)
    {
        if (!Editors.TryGetValue(projectId, out var state))
        {
            state = new ProjectEditorState();
            Editors[projectId] = state;
        }

        return state;
    }

    public SidebarSettings Sidebar(PanelDock dock) => dock == PanelDock.Right ? Right : Left;

    public bool SetWritingMode(WritingMode mode, bool on)
    {
        if (Writing.IsOn(mode) == on)
        {
            return false;
        }

        switch (mode)
        {
            case WritingMode.DistractionFree:
                Writing.DistractionFree = on;
                break;
            case WritingMode.Typewriter:
                Writing.Typewriter = on;
                break;
            default:
                Writing.PageView = on;
                break;
        }

        return true;
    }

    public IReadOnlyList<PanelPlacement> PanelsIn(PanelDock dock) =>
        Panels.Where(p => p.Dock == dock).OrderBy(p => p.Order).ToList();

    public PanelPlacement? Find(string panelId) => Panels.FirstOrDefault(p => p.PanelId == panelId);

    /// <summary>Moves a panel to a sidebar at the given index (0-based, clamped).</summary>
    public bool Move(string panelId, PanelDock target, int index)
    {
        if (target == PanelDock.Detached || Find(panelId) is not { } panel)
        {
            return false;
        }

        var list = PanelsIn(target).Where(p => p != panel).ToList();
        index = Math.Clamp(index, 0, list.Count);
        if (panel.Dock == target && PanelsIn(target).ToList().IndexOf(panel) == index)
        {
            return false;
        }

        var source = panel.Dock;
        list.Insert(index, panel);
        panel.Dock = target;
        Renumber(list);
        if (source != target)
        {
            Renumber(PanelsIn(source).ToList());
        }

        return true;
    }

    public bool Detach(string panelId, WindowBounds? bounds)
    {
        if (Find(panelId) is not { } panel)
        {
            return false;
        }

        if (panel.Dock == PanelDock.Detached)
        {
            if (bounds is null || bounds == panel.Bounds)
            {
                return false;
            }

            panel.Bounds = bounds;
            return true;
        }

        var source = panel.Dock;
        panel.LastDock = source;
        panel.LastOrder = panel.Order;
        panel.Dock = PanelDock.Detached;
        panel.Order = 0;
        panel.Bounds = bounds ?? panel.Bounds;
        Renumber(PanelsIn(source).ToList());
        return true;
    }

    /// <summary>Returns a detached panel to the sidebar and position it came from.</summary>
    public bool Redock(string panelId, WindowBounds? lastBounds = null)
    {
        if (Find(panelId) is not { Dock: PanelDock.Detached } panel)
        {
            return false;
        }

        if (lastBounds is not null)
        {
            panel.Bounds = lastBounds;
        }

        var target = panel.LastDock == PanelDock.Detached ? PanelDock.Left : panel.LastDock;
        var list = PanelsIn(target).ToList();
        list.Insert(Math.Clamp(panel.LastOrder, 0, list.Count), panel);
        panel.Dock = target;
        Renumber(list);
        return true;
    }

    public bool SetCollapsed(string panelId, bool collapsed)
    {
        if (Find(panelId) is not { } panel || panel.Collapsed == collapsed)
        {
            return false;
        }

        panel.Collapsed = collapsed;
        return true;
    }

    public bool SetSidebarMode(PanelDock dock, SidebarMode mode)
    {
        var sidebar = Sidebar(dock);
        mode = mode == SidebarMode.Collapsed ? SidebarMode.SlideOut : mode;
        if (sidebar.Mode == mode)
        {
            return false;
        }

        sidebar.Mode = mode;
        return true;
    }

    public bool SetSidebarWidth(PanelDock dock, int width)
    {
        var sidebar = Sidebar(dock);
        width = Math.Clamp(width, SidebarSettings.MinWidth, SidebarSettings.MaxWidth);
        if (sidebar.Width == width)
        {
            return false;
        }

        sidebar.Width = width;
        return true;
    }

    /// <summary>Drops unknown or duplicate panels, adds newly registered ones in their default sidebar, and fixes ordering.</summary>
    public void Normalize(PanelRegistry registry)
    {
        Editors ??= [];
        Writing ??= new WritingModes();
        foreach (var state in Editors.Values)
        {
            state.Normalize();
        }

        Left ??= new SidebarSettings();
        Right ??= new SidebarSettings();
        Left.Width = Math.Clamp(Left.Width, SidebarSettings.MinWidth, SidebarSettings.MaxWidth);
        Right.Width = Math.Clamp(Right.Width, SidebarSettings.MinWidth, SidebarSettings.MaxWidth);
        foreach (var sidebar in new[] { Left, Right }.Where(s => s.Mode == SidebarMode.Collapsed))
        {
            sidebar.Mode = SidebarMode.SlideOut;
        }

        Panels = (Panels ?? [])
            .Where(p => p is not null && registry.Find(p.PanelId) is not null)
            .GroupBy(p => p.PanelId)
            .Select(g => g.First())
            .ToList();

        foreach (var descriptor in registry.Panels)
        {
            if (Find(descriptor.Id) is null)
            {
                Panels.Add(new PanelPlacement
                {
                    PanelId = descriptor.Id,
                    Dock = descriptor.DefaultDock,
                    LastDock = descriptor.DefaultDock,
                    Order = int.MaxValue,
                });
            }
        }

        foreach (var panel in Panels.Where(p => p.LastDock == PanelDock.Detached))
        {
            panel.LastDock = registry.Find(panel.PanelId)!.DefaultDock;
        }

        Renumber(PanelsIn(PanelDock.Left).ToList());
        Renumber(PanelsIn(PanelDock.Right).ToList());
    }

    private static void Renumber(List<PanelPlacement> ordered)
    {
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Order = i;
        }
    }
}
