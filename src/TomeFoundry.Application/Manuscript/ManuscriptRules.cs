using System.Text.RegularExpressions;
using TomeFoundry.Domain.Manuscript;

namespace TomeFoundry.Application.Manuscript;

/// <summary>Counts words the same way the editor does: runs of non-whitespace characters.</summary>
public static partial class WordCounter
{
    public static int Words(string? text) => string.IsNullOrEmpty(text) ? 0 : Token().Count(text);

    public static int Characters(string? text) => string.IsNullOrEmpty(text) ? 0 : text.Replace("\n", "").Replace("\r", "").Length;

    [GeneratedRegex(@"\S+")]
    private static partial Regex Token();
}

/// <summary>
/// What may contain what. Parts, chapters and scenes belong to the manuscript body; pages belong to front or back
/// matter; folders may appear anywhere. A part can't sit inside a part or chapter, a chapter can't sit inside a
/// chapter, and scenes and pages have no children.
/// </summary>
public static class ManuscriptRules
{
    /// <summary>
    /// Checks a node placed under the given ancestor chain (nearest parent first, ending at a section container).
    /// Returns a user-facing reason when the placement isn't allowed.
    /// </summary>
    public static string? Check(ManuscriptNodeType type, IReadOnlyList<ManuscriptNodeType> ancestors)
    {
        if (type.IsContainer())
        {
            return "Front matter, the manuscript and back matter can't be moved.";
        }

        if (ancestors.Count == 0)
        {
            return "Every item must be inside front matter, the manuscript or back matter.";
        }

        var parent = ancestors[0];
        var section = ancestors[^1];
        if (parent.IsLeaf())
        {
            return $"A {Name(parent)} can't contain other items.";
        }

        return type switch
        {
            ManuscriptNodeType.Part when section != ManuscriptNodeType.Body => "Parts belong in the manuscript.",
            ManuscriptNodeType.Part when ancestors.Any(a => a is ManuscriptNodeType.Part or ManuscriptNodeType.Chapter) =>
                "A part can't be inside another part or a chapter.",
            ManuscriptNodeType.Chapter when section != ManuscriptNodeType.Body => "Chapters belong in the manuscript.",
            ManuscriptNodeType.Chapter when ancestors.Any(a => a == ManuscriptNodeType.Chapter) => "A chapter can't be inside another chapter.",
            ManuscriptNodeType.Scene when section != ManuscriptNodeType.Body => "Scenes belong in the manuscript.",
            ManuscriptNodeType.Page when section == ManuscriptNodeType.Body => "Pages belong in front or back matter.",
            _ => null,
        };
    }

    public static string Name(ManuscriptNodeType type) => type switch
    {
        ManuscriptNodeType.FrontMatter => "front matter",
        ManuscriptNodeType.Body => "manuscript",
        ManuscriptNodeType.BackMatter => "back matter",
        _ => type.ToString().ToLowerInvariant(),
    };

    /// <summary>Ready-made front- and back-matter pages (catalog 3.23, 3.24).</summary>
    public static readonly IReadOnlyList<string> FrontMatterPages =
        ["Title Page", "Copyright", "Dedication", "Epigraph", "Foreword", "Preface"];

    public static readonly IReadOnlyList<string> BackMatterPages =
        ["Acknowledgments", "About the Author", "Author's Note", "Appendix", "Glossary", "Also By"];
}
