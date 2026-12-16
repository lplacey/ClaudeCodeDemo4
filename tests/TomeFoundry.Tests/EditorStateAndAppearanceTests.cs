using TomeFoundry.Application.Preferences;
using TomeFoundry.Application.Styles;
using TomeFoundry.Domain.Styles;
using TomeFoundry.UI.Hosting;
using TomeFoundry.UI.Workspace;

namespace TomeFoundry.Tests;

public sealed class EditorStateAndAppearanceTests
{
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();
    private static readonly Guid C = Guid.NewGuid();

    [Fact]
    public void AResearchReferenceTakesTheSecondPaneUntilADocumentOrSplitOffReplacesIt()
    {
        var research = Guid.NewGuid();
        var state = new ProjectEditorState();
        state.OpenDocument(A);
        state.SetSplit(true);
        state.OpenDocument(B, inSecondary: true);

        Assert.True(state.ShowReference(research));
        Assert.Equal((true, research, (Guid?)null), (state.Split, state.Reference, state.Secondary));
        Assert.False(state.ShowReference(research));

        state.OpenDocument(C, inSecondary: true);
        Assert.Null(state.Reference);

        state.ShowReference(research);
        state.SetSplit(false);
        Assert.Null(state.Reference);

        // Showing a reference turns split screen on by itself.
        Assert.True(state.ShowReference(research));
        Assert.True(state.Split);
        Assert.True(state.CloseReference());
        Assert.Equal(A, state.Active);
    }

    [Fact]
    public void ManuscriptViewsAndStoryBibleReferencesAreSavedAndPruned()
    {
        var registry = new PanelRegistry();
        var model = WorkspaceLayoutModel.CreateDefault(registry);
        var state = model.EditorState(A);
        Assert.Equal(ManuscriptView.Document, state.View);
        Assert.True(state.SetView(ManuscriptView.Corkboard));
        Assert.False(state.SetView(ManuscriptView.Corkboard));
        Assert.True(state.SetCorkboardRoot(B));
        Assert.True(state.ShowReference(C, ReferenceKind.StoryElement));
        Assert.True(state.ShowReference(C, ReferenceKind.Research)); // same id, different kind

        state.ShowReference(C, ReferenceKind.StoryElement);
        var restored = WorkspaceLayoutModel.Deserialize(model.Serialize(), registry).EditorState(A);
        Assert.Equal((ManuscriptView.Corkboard, B, C, ReferenceKind.StoryElement), (restored.View, restored.CorkboardRoot, restored.Reference, restored.ReferenceKind));

        // A corkboard item that was deleted falls back to the whole manuscript.
        Assert.True(restored.Prune(new HashSet<Guid>()));
        Assert.Null(restored.CorkboardRoot);

        // Layouts saved before Phase 1.5 open in the document view.
        var oldLayout = "{\"Editors\":{\"" + A + "\":{\"Open\":[]}}}";
        Assert.Equal(ManuscriptView.Document, WorkspaceLayoutModel.Deserialize(oldLayout, registry).EditorState(A).View);
    }

    [Fact]
    public void WritingModesAreSavedWithTheLayout()
    {
        var registry = new PanelRegistry();
        var model = WorkspaceLayoutModel.CreateDefault(registry);
        Assert.False(model.Writing.DistractionFree);
        Assert.True(model.SetWritingMode(WritingMode.DistractionFree, true));
        Assert.False(model.SetWritingMode(WritingMode.DistractionFree, true));
        Assert.True(model.SetWritingMode(WritingMode.PageView, true));
        model.EditorState(A).ShowReference(B);

        var restored = WorkspaceLayoutModel.Deserialize(model.Serialize(), registry);
        Assert.Equal((true, false, true), (restored.Writing.DistractionFree, restored.Writing.Typewriter, restored.Writing.PageView));
        Assert.Equal(B, restored.EditorState(A).Reference);

        // Layouts saved before Phase 1.2 have no writing modes.
        var old = WorkspaceLayoutModel.Deserialize("""{"Version":1,"Writing":null}""", registry);
        Assert.False(old.Writing.Typewriter);
    }

    [Fact]
    public void OpeningDocumentsAddsTabsAndSetsTheActiveOne()
    {
        var state = new ProjectEditorState();

        Assert.True(state.OpenDocument(A));
        Assert.True(state.OpenDocument(B));
        Assert.False(state.OpenDocument(B));

        Assert.Equal([A, B], state.Open);
        Assert.Equal(B, state.Active);
    }

    [Fact]
    public void ClosingTheActiveTabActivatesItsNeighbour()
    {
        var state = new ProjectEditorState();
        state.OpenDocument(A);
        state.OpenDocument(B);
        state.OpenDocument(C);
        state.OpenDocument(B);

        Assert.True(state.CloseDocument(B));
        Assert.Equal([A, C], state.Open);
        Assert.Equal(C, state.Active);
        Assert.False(state.CloseDocument(B));
    }

    [Fact]
    public void SplitScreenShowsADifferentSecondDocument()
    {
        var state = new ProjectEditorState();
        state.OpenDocument(A);
        state.SetSplit(true);

        Assert.True(state.OpenDocument(B, inSecondary: true));
        Assert.Equal((A, B), (state.Active!.Value, state.Secondary!.Value));

        // Opening the secondary document in the main pane clears it from the second pane.
        state.OpenDocument(B);
        Assert.Equal(B, state.Active);
        Assert.Null(state.Secondary);

        state.OpenDocument(A, inSecondary: true);
        state.SetSplit(false);
        Assert.Null(state.Secondary);
    }

    [Fact]
    public void OpeningADocumentLeavesContinuousView()
    {
        var state = new ProjectEditorState();
        state.SetContinuous(C);
        state.OpenDocument(A);
        Assert.Null(state.Continuous);
    }

    [Fact]
    public void PruneDropsDeletedDocuments()
    {
        var state = new ProjectEditorState();
        state.OpenDocument(A);
        state.OpenDocument(B);
        state.SetSplit(true);
        state.OpenDocument(C, inSecondary: true);
        state.SetContinuous(B);

        Assert.True(state.Prune(new HashSet<Guid> { A }));
        Assert.Equal([A], state.Open);
        Assert.Equal(A, state.Active);
        Assert.Null(state.Secondary);
        Assert.Null(state.Continuous);
        Assert.False(state.Prune(new HashSet<Guid> { A }));
    }

    [Fact]
    public void KeepsAtMostTwelveTabs()
    {
        var state = new ProjectEditorState();
        var ids = Enumerable.Range(0, 15).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids)
        {
            state.OpenDocument(id);
        }

        Assert.Equal(ProjectEditorState.MaxOpenDocuments, state.Open.Count);
        Assert.Equal(ids[^1], state.Active);
        Assert.DoesNotContain(ids[0], state.Open);
    }

    [Fact]
    public void EditorStatePersistsInTheLayout()
    {
        var registry = new PanelRegistry();
        var layout = WorkspaceLayoutModel.CreateDefault(registry);
        var project = Guid.NewGuid();
        layout.EditorState(project).OpenDocument(A);
        layout.EditorState(project).SetSplit(true);

        var restored = WorkspaceLayoutModel.Deserialize(layout.Serialize(), registry);
        Assert.Equal([A], restored.EditorState(project).Open);
        Assert.True(restored.EditorState(project).Split);
    }

    [Fact]
    public void StyleSheetCssUsesTypedValuesOnly()
    {
        var id = Guid.NewGuid();
        var css = Appearance.StyleSheetCss(
        [
            new StyleModel(id, "x\"; } body { display:none", StyleKind.Paragraph, 0, "garamond", 14, true, true, false, true,
                "#7a1f1f", TextAlignment.Center, 1.5, 1, 2, 0, 1.25),
            new StyleModel(Guid.NewGuid(), "Bad colour", StyleKind.Character, 0, "unknown-font", null, false, false, true, false,
                "red;background:url(evil)", null, null, null, null, null, null),
        ]);

        Assert.Contains($"[data-style=\"{id:D}\"]", css);
        Assert.Contains("font-family: Garamond, 'EB Garamond', 'Palatino Linotype', serif;", css);
        Assert.Contains("font-size: 14pt; font-weight: 700; font-style: italic; font-variant: small-caps; color: #7a1f1f; text-align: center; line-height: 1.5; margin-top: 1em; margin-bottom: 2em; text-indent: 0em; margin-left: 1.25em;", css);
        Assert.DoesNotContain("display:none", css);      // style names never reach the CSS
        Assert.DoesNotContain("url(", css);               // invalid colours are dropped
        Assert.Contains("font-family: 'Literata'", css);  // unknown fonts fall back to the default
    }

    [Fact]
    public void PreferencesMapToTheBrowser()
    {
        dynamic client = Appearance.ToClient(new EditorPreferences { Theme = AppTheme.Dark, EditorTheme = EditorTheme.HighContrast, EditorFont = "atkinson", AccessibleInterfaceFont = true });
        Assert.Equal("dark", (string)client.theme);
        Assert.Equal("highcontrast", (string)client.editorTheme);
        Assert.Contains("Atkinson Hyperlegible", (string)client.editorFont);
        Assert.Contains("Atkinson Hyperlegible", (string)client.interfaceFont);
    }
}
