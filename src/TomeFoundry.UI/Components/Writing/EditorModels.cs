namespace TomeFoundry.UI.Components.Writing;

/// <summary>Formatting at the cursor, reported by the editor (tome-editor.js selectionState) to drive the toolbar.</summary>
public sealed class EditorSelectionState
{
    public bool Bold { get; set; }

    public bool Italic { get; set; }

    public bool Underline { get; set; }

    public bool Strike { get; set; }

    public bool Highlight { get; set; }

    public bool BulletList { get; set; }

    public bool OrderedList { get; set; }

    public bool Blockquote { get; set; }

    /// <summary>0 for a normal paragraph, otherwise the heading level.</summary>
    public int Heading { get; set; }

    public string Align { get; set; } = "left";

    public string? StyleId { get; set; }

    public string? CharStyleId { get; set; }

    public string? FontFamily { get; set; }

    public string? FontSize { get; set; }

    public bool CanUndo { get; set; }

    public bool CanRedo { get; set; }

    public int SelectedWords { get; set; }
}

public sealed record DocumentStats(int Words, int Characters);

public enum SaveStatus
{
    Saved,
    Unsaved,
    Saving,
    Error,
}

/// <summary>One half of a document split at the cursor (tome-editor.js splitAtCursor).</summary>
public sealed class SplitPart
{
    public string Json { get; set; } = "";

    public string Text { get; set; } = "";
}

public sealed class SplitResult
{
    public SplitPart Before { get; set; } = new();

    public SplitPart After { get; set; } = new();
}

/// <summary>Unsaved content returned when an editor is closed.</summary>
public sealed class PendingContent
{
    public string Json { get; set; } = "";

    public string Text { get; set; } = "";
}

public sealed class FindResult
{
    public int Count { get; set; }

    public int Index { get; set; }
}

/// <summary>What a <see cref="DocumentEditor"/> edits: a manuscript item's text, a research item's notes, or a Story Bible entry's notes.</summary>
public enum EditorDocumentKind
{
    Manuscript,
    ResearchNote,
    StoryElement,
}
