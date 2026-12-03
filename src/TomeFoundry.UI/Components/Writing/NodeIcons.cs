using TomeFoundry.Domain.Manuscript;

namespace TomeFoundry.UI.Components.Writing;

/// <summary>Icons and labels for manuscript items, shared by the tree, tabs and panels.</summary>
public static class NodeIcons
{
    public static string For(ManuscriptNodeType type) => type switch
    {
        ManuscriptNodeType.FrontMatter => "📑",
        ManuscriptNodeType.Body => "📚",
        ManuscriptNodeType.BackMatter => "📑",
        ManuscriptNodeType.Part => "📕",
        ManuscriptNodeType.Chapter => "📖",
        ManuscriptNodeType.Scene => "📝",
        ManuscriptNodeType.Folder => "📁",
        _ => "📄",
    };

    public static string Label(ManuscriptNodeType type) => type switch
    {
        ManuscriptNodeType.FrontMatter => "Front matter",
        ManuscriptNodeType.Body => "Manuscript",
        ManuscriptNodeType.BackMatter => "Back matter",
        _ => type.ToString(),
    };

    public static string Label(NodeStatus status) => status == NodeStatus.None ? "No status" : status.ToString();
}
