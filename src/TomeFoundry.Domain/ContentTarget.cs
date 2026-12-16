namespace TomeFoundry.Domain;

/// <summary>
/// The kinds of content that comments and snapshots can attach to. Those rows are keyed by (TargetType, TargetId),
/// so they have no foreign keys; the services check the target and clean up after it.
/// </summary>
public enum ContentTarget
{
    Manuscript,
    Research,
    StoryElement,
}
