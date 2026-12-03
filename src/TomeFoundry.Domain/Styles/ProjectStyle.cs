namespace TomeFoundry.Domain.Styles;

/// <summary>
/// A named paragraph or character style in a project's style sheet (catalog 2.35). Text refers to styles by id,
/// so renaming a style keeps the formatting. Values are typed (not free CSS) so they can be rendered safely.
/// </summary>
public class ProjectStyle : EntityBase
{
    public Guid ProjectId { get; set; }

    public string Name { get; set; } = "";

    public StyleKind Kind { get; set; }

    public int SortOrder { get; set; }

    /// <summary>A key from the font catalog, or null to inherit the editor font.</summary>
    public string? FontKey { get; set; }

    public int? FontSizePt { get; set; }

    public bool Bold { get; set; }

    public bool Italic { get; set; }

    public bool Underline { get; set; }

    public bool SmallCaps { get; set; }

    /// <summary>#RRGGBB, or null for the theme's text colour.</summary>
    public string? Color { get; set; }

    // Paragraph styles only.
    public TextAlignment? Alignment { get; set; }

    public double? LineHeight { get; set; }

    public double? SpaceBeforeEm { get; set; }

    public double? SpaceAfterEm { get; set; }

    public double? FirstLineIndentEm { get; set; }

    public double? IndentEm { get; set; }
}

public enum StyleKind
{
    Paragraph,
    Character,
}

public enum TextAlignment
{
    Left,
    Center,
    Right,
    Justify,
}
