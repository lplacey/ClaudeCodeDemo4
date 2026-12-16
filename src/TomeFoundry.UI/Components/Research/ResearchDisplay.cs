using System.Globalization;
using TomeFoundry.Domain.Research;

namespace TomeFoundry.UI.Components.Research;

/// <summary>Icons and labels for research items, shared by the Research and Notes panels and the reference pane.</summary>
public static class ResearchDisplay
{
    public static string Icon(ResearchKind kind) => kind switch
    {
        ResearchKind.Note => "📝",
        ResearchKind.Image => "🖼",
        ResearchKind.Pdf => "📄",
        ResearchKind.Link => "🔗",
        _ => "📎",
    };

    public static string Label(ResearchKind kind) => kind switch
    {
        ResearchKind.Pdf => "PDF",
        ResearchKind.Link => "Link",
        _ => kind.ToString(),
    };

    /// <summary>Plural labels for the Research panel's filter.</summary>
    public static string Plural(ResearchKind kind) => kind switch
    {
        ResearchKind.Pdf => "PDFs",
        _ => $"{Label(kind)}s",
    };

    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => (bytes / 1024d).ToString("0.#", CultureInfo.CurrentCulture) + " KB",
        _ => (bytes / (1024d * 1024)).ToString("0.#", CultureInfo.CurrentCulture) + " MB",
    };
}
