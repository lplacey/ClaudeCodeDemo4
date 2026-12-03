using System.Globalization;
using System.Text;
using TomeFoundry.Application.Preferences;
using TomeFoundry.Application.Styles;
using TomeFoundry.Domain.Styles;

namespace TomeFoundry.UI.Hosting;

/// <summary>Turns preferences and style sheets into what the browser needs (appearance.js values and CSS).</summary>
public static class Appearance
{
    private const string DefaultInterfaceFont = "'Segoe UI', system-ui, -apple-system, 'Helvetica Neue', Arial, sans-serif";

    /// <summary>The object passed to appearance.js applyPreferences.</summary>
    public static object ToClient(EditorPreferences p) => new
    {
        theme = p.Theme.ToString().ToLowerInvariant(),
        editorTheme = p.EditorTheme.ToString().ToLowerInvariant(),
        editorFont = FontCatalog.Find(p.EditorFont).CssStack,
        editorFontSizePx = p.EditorFontSizePx,
        lineSpacing = p.LineSpacing,
        paragraphSpacingEm = p.ParagraphSpacingEm,
        firstLineIndentEm = p.FirstLineIndentEm,
        pageWidthPx = p.PageWidthPx,
        interfaceScalePercent = p.InterfaceScalePercent,
        interfaceFont = p.AccessibleInterfaceFont ? FontCatalog.Find("atkinson").CssStack : DefaultInterfaceFont,
    };

    /// <summary>
    /// CSS for a project's style sheet. Text refers to styles by id (data-style / data-cstyle attributes).
    /// Built only from typed, validated values, so nothing user-typed reaches the CSS.
    /// </summary>
    public static string StyleSheetCss(IEnumerable<StyleModel> styles)
    {
        var css = new StringBuilder();
        foreach (var s in styles)
        {
            var selector = s.Kind == StyleKind.Paragraph
                ? $".tf-prose [data-style=\"{s.Id:D}\"]"
                : $".tf-prose [data-cstyle=\"{s.Id:D}\"]";
            css.Append(selector).Append(" {");
            if (s.FontKey is not null)
            {
                css.Append(" font-family: ").Append(FontCatalog.Find(s.FontKey).CssStack).Append(';');
            }

            if (s.FontSizePt is { } size)
            {
                css.Append(" font-size: ").Append(size.ToString(CultureInfo.InvariantCulture)).Append("pt;");
            }

            if (s.Bold)
            {
                css.Append(" font-weight: 700;");
            }

            if (s.Italic)
            {
                css.Append(" font-style: italic;");
            }

            if (s.Underline)
            {
                css.Append(" text-decoration: underline;");
            }

            if (s.SmallCaps)
            {
                css.Append(" font-variant: small-caps;");
            }

            if (s.Color is { } color && color.Length == 7 && color[0] == '#' && color[1..].All(Uri.IsHexDigit))
            {
                css.Append(" color: ").Append(color).Append(';');
            }

            if (s.Alignment is { } align)
            {
                css.Append(" text-align: ").Append(align.ToString().ToLowerInvariant()).Append(';');
            }

            Em(css, "line-height", s.LineHeight, unit: "");
            Em(css, "margin-top", s.SpaceBeforeEm);
            Em(css, "margin-bottom", s.SpaceAfterEm);
            Em(css, "text-indent", s.FirstLineIndentEm);
            Em(css, "margin-left", s.IndentEm);
            css.Append(" }\n");
        }

        return css.ToString();
    }

    private static void Em(StringBuilder css, string property, double? value, string unit = "em")
    {
        if (value is { } v)
        {
            css.Append(' ').Append(property).Append(": ").Append(v.ToString("0.##", CultureInfo.InvariantCulture)).Append(unit).Append(';');
        }
    }
}
