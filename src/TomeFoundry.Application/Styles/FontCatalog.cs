namespace TomeFoundry.Application.Styles;

public enum FontCategory
{
    Serif,
    SansSerif,
    Monospace,
    Accessible,
}

/// <summary>A font the editor offers. Bundled fonts ship with the app; the others fall back through common system fonts.</summary>
public sealed record FontOption(string Key, string Name, string CssStack, FontCategory Category, bool Bundled);

/// <summary>The fonts available for writing, styles and the interface (catalog 2.7, 2.33).</summary>
public static class FontCatalog
{
    public const string DefaultKey = "literata";

    public static readonly IReadOnlyList<FontOption> All =
    [
        new("literata", "Literata", "'Literata', Georgia, serif", FontCategory.Serif, Bundled: true),
        new("georgia", "Georgia", "Georgia, 'Times New Roman', serif", FontCategory.Serif, Bundled: false),
        new("times", "Times New Roman", "'Times New Roman', Times, serif", FontCategory.Serif, Bundled: false),
        new("garamond", "Garamond", "Garamond, 'EB Garamond', 'Palatino Linotype', serif", FontCategory.Serif, Bundled: false),
        new("palatino", "Palatino", "'Palatino Linotype', Palatino, 'Book Antiqua', serif", FontCategory.Serif, Bundled: false),
        new("cambria", "Cambria", "Cambria, Georgia, serif", FontCategory.Serif, Bundled: false),
        new("sans", "System sans-serif", "'Segoe UI', system-ui, -apple-system, 'Helvetica Neue', Arial, sans-serif", FontCategory.SansSerif, Bundled: false),
        new("courier", "Courier", "'Courier New', Courier, monospace", FontCategory.Monospace, Bundled: false),
        new("atkinson", "Atkinson Hyperlegible", "'Atkinson Hyperlegible', 'Segoe UI', sans-serif", FontCategory.Accessible, Bundled: true),
        new("opendyslexic", "OpenDyslexic", "'OpenDyslexic', 'Comic Sans MS', sans-serif", FontCategory.Accessible, Bundled: true),
    ];

    private static readonly Dictionary<string, FontOption> ByKey = All.ToDictionary(f => f.Key);

    public static bool IsKnown(string? key) => key is not null && ByKey.ContainsKey(key);

    public static FontOption Find(string? key) => key is not null && ByKey.TryGetValue(key, out var font) ? font : ByKey[DefaultKey];
}
