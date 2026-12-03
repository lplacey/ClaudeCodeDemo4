using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Authorization;
using TomeFoundry.Domain.Styles;

namespace TomeFoundry.Application.Styles;

public sealed record StyleModel(
    Guid Id, string Name, StyleKind Kind, int SortOrder, string? FontKey, int? FontSizePt,
    bool Bold, bool Italic, bool Underline, bool SmallCaps, string? Color, TextAlignment? Alignment,
    double? LineHeight, double? SpaceBeforeEm, double? SpaceAfterEm, double? FirstLineIndentEm, double? IndentEm);

/// <summary>Editable style properties (bound by the style sheet editor).</summary>
public sealed class StyleInput
{
    [Required(ErrorMessage = "A style name is required.")]
    [MaxLength(60)]
    public string Name { get; set; } = "";

    public StyleKind Kind { get; set; }

    public string? FontKey { get; set; }

    [Range(6, 96)]
    public int? FontSizePt { get; set; }

    public bool Bold { get; set; }

    public bool Italic { get; set; }

    public bool Underline { get; set; }

    public bool SmallCaps { get; set; }

    [RegularExpression("^#[0-9a-fA-F]{6}$", ErrorMessage = "Colours are written like #333333.")]
    public string? Color { get; set; }

    public TextAlignment? Alignment { get; set; }

    [Range(0.8, 4)]
    public double? LineHeight { get; set; }

    [Range(0, 10)]
    public double? SpaceBeforeEm { get; set; }

    [Range(0, 10)]
    public double? SpaceAfterEm { get; set; }

    [Range(0, 10)]
    public double? FirstLineIndentEm { get; set; }

    [Range(0, 10)]
    public double? IndentEm { get; set; }

    public static StyleInput From(StyleModel s) => new()
    {
        Name = s.Name, Kind = s.Kind, FontKey = s.FontKey, FontSizePt = s.FontSizePt, Bold = s.Bold, Italic = s.Italic,
        Underline = s.Underline, SmallCaps = s.SmallCaps, Color = s.Color, Alignment = s.Alignment, LineHeight = s.LineHeight,
        SpaceBeforeEm = s.SpaceBeforeEm, SpaceAfterEm = s.SpaceAfterEm, FirstLineIndentEm = s.FirstLineIndentEm, IndentEm = s.IndentEm,
    };
}

/// <summary>Per-project style sheets: named paragraph and character styles (catalog 2.35).</summary>
public sealed class StyleService(IAppDbContext db, IProjectAuthorizer authorizer)
{
    public async Task<IReadOnlyList<StyleModel>> ListAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.View, cancellationToken);
        if (!await db.ProjectStyles.AnyAsync(s => s.ProjectId == projectId, cancellationToken))
        {
            // Projects created before style sheets existed get the defaults on first use.
            db.ProjectStyles.AddRange(CreateDefaults(projectId));
            await db.SaveChangesAsync(cancellationToken);
        }

        return await db.ProjectStyles.AsNoTracking()
            .Where(s => s.ProjectId == projectId)
            .OrderBy(s => s.Kind).ThenBy(s => s.SortOrder).ThenBy(s => s.Name)
            .Select(s => new StyleModel(s.Id, s.Name, s.Kind, s.SortOrder, s.FontKey, s.FontSizePt, s.Bold, s.Italic, s.Underline,
                s.SmallCaps, s.Color, s.Alignment, s.LineHeight, s.SpaceBeforeEm, s.SpaceAfterEm, s.FirstLineIndentEm, s.IndentEm))
            .ToListAsync(cancellationToken);
    }

    /// <summary>Creates a style (when <paramref name="styleId"/> is null) or updates one. Returns its id.</summary>
    public async Task<Guid> SaveAsync(Guid projectId, Guid? styleId, StyleInput input, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.Edit, cancellationToken);
        Validate(input);
        var name = input.Name.Trim();
        if (await db.ProjectStyles.AnyAsync(s => s.ProjectId == projectId && s.Kind == input.Kind && s.Name == name && s.Id != styleId, cancellationToken))
        {
            throw new AppValidationException($"There's already a {input.Kind.ToString().ToLowerInvariant()} style called '{name}'.");
        }

        ProjectStyle style;
        if (styleId is { } id)
        {
            style = await db.ProjectStyles.FirstOrDefaultAsync(s => s.Id == id && s.ProjectId == projectId, cancellationToken)
                ?? throw new NotFoundException("The style doesn't exist.");
        }
        else
        {
            style = new ProjectStyle
            {
                ProjectId = projectId,
                Kind = input.Kind,
                SortOrder = await db.ProjectStyles.CountAsync(s => s.ProjectId == projectId && s.Kind == input.Kind, cancellationToken),
            };
            db.ProjectStyles.Add(style);
        }

        Apply(input, style);
        await db.SaveChangesAsync(cancellationToken);
        return style.Id;
    }

    /// <summary>Deletes a style. Text that used it keeps its words and falls back to the default formatting.</summary>
    public async Task DeleteAsync(Guid projectId, Guid styleId, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.Edit, cancellationToken);
        var style = await db.ProjectStyles.FirstOrDefaultAsync(s => s.Id == styleId && s.ProjectId == projectId, cancellationToken)
            ?? throw new NotFoundException("The style doesn't exist.");
        db.ProjectStyles.Remove(style);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The style sheet every new project starts with.</summary>
    public static IReadOnlyList<ProjectStyle> CreateDefaults(Guid projectId)
    {
        var order = 0;
        ProjectStyle Paragraph(string name, Action<ProjectStyle> configure)
        {
            var style = new ProjectStyle { ProjectId = projectId, Kind = StyleKind.Paragraph, Name = name, SortOrder = order++ };
            configure(style);
            return style;
        }

        var paragraphs = new[]
        {
            Paragraph("First Paragraph", s => s.FirstLineIndentEm = 0),
            Paragraph("Indented", s => s.FirstLineIndentEm = 1.5),
            Paragraph("Block Quote", s => { s.IndentEm = 2; s.Italic = true; }),
            Paragraph("Centered", s => s.Alignment = TextAlignment.Center),
            Paragraph("Scene Break", s => { s.Alignment = TextAlignment.Center; s.SpaceBeforeEm = 1; s.SpaceAfterEm = 1; }),
            Paragraph("Letter", s => { s.Italic = true; s.IndentEm = 1; }),
        };
        order = 0;
        ProjectStyle Character(string name, Action<ProjectStyle> configure)
        {
            var style = new ProjectStyle { ProjectId = projectId, Kind = StyleKind.Character, Name = name, SortOrder = order++ };
            configure(style);
            return style;
        }

        var characters = new[]
        {
            Character("Emphasis", s => s.Italic = true),
            Character("Strong", s => s.Bold = true),
            Character("Foreign Word", s => s.Italic = true),
            Character("Thought", s => s.Italic = true),
            Character("Small Caps", s => s.SmallCaps = true),
        };
        return [.. paragraphs, .. characters];
    }

    private static void Apply(StyleInput input, ProjectStyle style)
    {
        var paragraph = input.Kind == StyleKind.Paragraph;
        style.Name = input.Name.Trim();
        style.FontKey = FontCatalog.IsKnown(input.FontKey) ? input.FontKey : null;
        style.FontSizePt = input.FontSizePt;
        style.Bold = input.Bold;
        style.Italic = input.Italic;
        style.Underline = input.Underline;
        style.SmallCaps = input.SmallCaps;
        style.Color = string.IsNullOrWhiteSpace(input.Color) ? null : input.Color.ToLowerInvariant();
        style.Alignment = paragraph ? input.Alignment : null;
        style.LineHeight = paragraph ? input.LineHeight : null;
        style.SpaceBeforeEm = paragraph ? input.SpaceBeforeEm : null;
        style.SpaceAfterEm = paragraph ? input.SpaceAfterEm : null;
        style.FirstLineIndentEm = paragraph ? input.FirstLineIndentEm : null;
        style.IndentEm = paragraph ? input.IndentEm : null;
    }

    private static void Validate(StyleInput input)
    {
        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(input, new ValidationContext(input), results, validateAllProperties: true)
            || string.IsNullOrWhiteSpace(input.Name))
        {
            throw new AppValidationException(results.FirstOrDefault()?.ErrorMessage ?? "A style name is required.");
        }

        if (input.FontKey is not null && !FontCatalog.IsKnown(input.FontKey))
        {
            throw new AppValidationException("Unknown font.");
        }
    }
}
