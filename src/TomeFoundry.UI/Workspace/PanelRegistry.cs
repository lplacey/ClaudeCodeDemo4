using TomeFoundry.UI.Components.Panels;

namespace TomeFoundry.UI.Workspace;

public enum PanelDock
{
    Left,
    Right,
    Detached,
}

/// <summary>Describes a sidebar panel. Panels are registered once and can be placed in either sidebar or a separate window.</summary>
public sealed record PanelDescriptor(
    string Id,
    string Title,
    string Icon,
    Type ComponentType,
    PanelDock DefaultDock,
    string AvailableIn,
    string Description);

/// <summary>The 12 workspace panels (catalog 15.27 and 15.28). Order here is the default order within each sidebar.</summary>
public sealed class PanelRegistry
{
    public PanelRegistry()
    {
        Panels =
        [
            new("project-explorer", "Project Explorer", "📁", typeof(ProjectExplorerPanel), PanelDock.Left, "Phase 0", "Browse and open your projects."),
            new("chapters", "Chapters", "📖", typeof(ManuscriptPanel), PanelDock.Left, "Phase 1.0", "The manuscript tree: parts, chapters, scenes and front/back matter."),
            new("scenes", "Scenes", "🎬", typeof(ScenesPanel), PanelDock.Left, "Phase 1.0", "Scenes within the selected chapter."),
            new("characters", "Characters", "👤", typeof(PlaceholderPanel), PanelDock.Left, "Phase 1.5", "Character list from the Story Bible."),
            new("locations", "Locations", "📍", typeof(PlaceholderPanel), PanelDock.Left, "Phase 1.5", "Location list from the Story Bible."),
            new("plotlines", "Plotlines", "🧵", typeof(PlaceholderPanel), PanelDock.Left, "Phase 2", "Plots, subplots and story arcs."),
            new("research", "Research", "🔎", typeof(ResearchPanel), PanelDock.Left, "Phase 1.2", "Notes, images, PDFs, links and files."),
            new("scene-details", "Scene Details", "🧾", typeof(SceneDetailsPanel), PanelDock.Right, "Phase 1.0", "Status, summary and metadata of the current scene."),
            new("character-references", "Character References", "🔗", typeof(PlaceholderPanel), PanelDock.Right, "Phase 2", "Characters mentioned in the current scene."),
            new("writing-goals", "Writing Goals", "🎯", typeof(PlaceholderPanel), PanelDock.Right, "Phase 1.5", "Session, daily and project word counts."),
            new("ai-assistant", "AI Assistant", "✨", typeof(PlaceholderPanel), PanelDock.Right, "Phase 2", "Optional, manuscript-aware assistance."),
            new("notes", "Notes", "📝", typeof(NotesPanel), PanelDock.Right, "Phase 1.2", "Notes and research for the current chapter or scene."),
        ];
        byId = Panels.ToDictionary(p => p.Id);
    }

    private readonly Dictionary<string, PanelDescriptor> byId;

    public IReadOnlyList<PanelDescriptor> Panels { get; }

    public PanelDescriptor? Find(string id) => byId.GetValueOrDefault(id);
}
