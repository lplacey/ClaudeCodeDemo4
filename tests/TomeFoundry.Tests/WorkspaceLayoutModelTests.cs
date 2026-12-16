using TomeFoundry.UI.Workspace;

namespace TomeFoundry.Tests;

public sealed class WorkspaceLayoutModelTests
{
    private readonly PanelRegistry registry = new();

    private static string[] Ids(WorkspaceLayoutModel model, PanelDock dock) =>
        model.PanelsIn(dock).Select(p => p.PanelId).ToArray();

    [Fact]
    public void DefaultLayoutMatchesTheRequirements()
    {
        var model = WorkspaceLayoutModel.CreateDefault(registry);

        Assert.Equal(["project-explorer", "chapters", "scenes", "characters", "locations", "plotlines", "research", "stash"], Ids(model, PanelDock.Left));
        Assert.Equal(["scene-details", "character-references", "writing-goals", "ai-assistant", "notes", "comments"], Ids(model, PanelDock.Right));
        Assert.Equal(SidebarMode.Pinned, model.Left.Mode);
        Assert.Equal(SidebarMode.Pinned, model.Right.Mode);
    }

    [Fact]
    public void MovesPanelBetweenSidebars()
    {
        var model = WorkspaceLayoutModel.CreateDefault(registry);

        Assert.True(model.Move("characters", PanelDock.Right, 1));

        Assert.Equal(["project-explorer", "chapters", "scenes", "locations", "plotlines", "research", "stash"], Ids(model, PanelDock.Left));
        Assert.Equal(["scene-details", "characters", "character-references", "writing-goals", "ai-assistant", "notes", "comments"], Ids(model, PanelDock.Right));
        Assert.Equal(Enumerable.Range(0, 7), model.PanelsIn(PanelDock.Right).Select(p => p.Order));
    }

    [Fact]
    public void ReordersWithinSidebarAndClampsIndex()
    {
        var model = WorkspaceLayoutModel.CreateDefault(registry);

        Assert.True(model.Move("project-explorer", PanelDock.Left, 99));
        Assert.Equal("project-explorer", Ids(model, PanelDock.Left)[^1]);
        Assert.False(model.Move("project-explorer", PanelDock.Left, 7));
        Assert.False(model.Move("unknown", PanelDock.Left, 0));
        Assert.False(model.Move("notes", PanelDock.Detached, 0));
    }

    [Fact]
    public void DetachAndRedockReturnsToPreviousPosition()
    {
        var model = WorkspaceLayoutModel.CreateDefault(registry);
        var bounds = new WindowBounds(100, 120, 420, 640);

        Assert.True(model.Detach("locations", bounds));
        Assert.DoesNotContain("locations", Ids(model, PanelDock.Left));
        Assert.Equal(["locations"], Ids(model, PanelDock.Detached));
        Assert.False(model.Detach("locations", bounds));

        var closedAt = new WindowBounds(300, 200, 500, 700);
        Assert.True(model.Redock("locations", closedAt));
        Assert.Equal(4, model.PanelsIn(PanelDock.Left).ToList().FindIndex(p => p.PanelId == "locations"));
        Assert.Equal(closedAt, model.Find("locations")!.Bounds);
        Assert.False(model.Redock("locations"));
    }

    [Fact]
    public void SerializationRoundTripsEverything()
    {
        var model = WorkspaceLayoutModel.CreateDefault(registry);
        model.Move("locations", PanelDock.Right, 0);
        model.Detach("notes", new WindowBounds(1, 2, 300, 400));
        model.SetCollapsed("research", true);
        model.SetSidebarMode(PanelDock.Left, SidebarMode.SlideOut);
        model.SetSidebarMode(PanelDock.Right, SidebarMode.SlideOut);
        model.SetSidebarWidth(PanelDock.Left, 333);

        var restored = WorkspaceLayoutModel.Deserialize(model.Serialize(), registry);

        Assert.Equal(model.Serialize(), restored.Serialize());
        Assert.Equal(SidebarMode.SlideOut, restored.Left.Mode);
        Assert.Equal(333, restored.Left.Width);
        Assert.True(restored.Find("research")!.Collapsed);
        Assert.Equal(PanelDock.Detached, restored.Find("notes")!.Dock);
        Assert.Contains("\"SlideOut\"", model.Serialize());
    }

    [Fact]
    public void RetiredCollapsedModeLoadsAsUnpinned()
    {
        var model = WorkspaceLayoutModel.Deserialize("""{"Left":{"Mode":"Collapsed","Width":320},"Right":{"Mode":"Pinned"}}""", registry);

        Assert.Equal(SidebarMode.SlideOut, model.Left.Mode);
        Assert.Equal(320, model.Left.Width);
        Assert.Equal(SidebarMode.Pinned, model.Right.Mode);
        Assert.True(model.SetSidebarMode(PanelDock.Right, SidebarMode.Collapsed));
        Assert.Equal(SidebarMode.SlideOut, model.Right.Mode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"Panels\":null,\"Left\":null}")]
    public void InvalidJsonFallsBackToDefault(string? json)
    {
        var model = WorkspaceLayoutModel.Deserialize(json, registry);
        Assert.Equal(WorkspaceLayoutModel.CreateDefault(registry).Serialize(), model.Serialize());
    }

    [Fact]
    public void NormalizeDropsUnknownAndAddsMissingPanels()
    {
        var json = """{"Panels":[{"PanelId":"notes","Dock":"Left","Order":0},{"PanelId":"retired-panel","Dock":"Left","Order":1},{"PanelId":"notes","Dock":"Right","Order":5}],"Left":{"Width":5000}}""";

        var model = WorkspaceLayoutModel.Deserialize(json, registry);

        Assert.Equal(registry.Panels.Count, model.Panels.Count);
        Assert.Null(model.Find("retired-panel"));
        Assert.Equal("notes", Ids(model, PanelDock.Left)[0]);
        Assert.Equal(SidebarSettings.MaxWidth, model.Left.Width);
    }
}
