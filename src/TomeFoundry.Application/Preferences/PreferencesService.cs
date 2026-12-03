using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Styles;
using TomeFoundry.Domain.Preferences;

namespace TomeFoundry.Application.Preferences;

public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>The writing surface's colours, independent of the interface theme (catalog 2.32).</summary>
public enum EditorTheme
{
    Paper,
    Sepia,
    Night,
    HighContrast,
}

/// <summary>Appearance and typography preferences (catalog 2.7–2.10, 2.31–2.33, 15.13–15.15). Values are clamped on save.</summary>
public sealed class EditorPreferences
{
    public AppTheme Theme { get; set; } = AppTheme.System;

    public EditorTheme EditorTheme { get; set; } = EditorTheme.Paper;

    public string EditorFont { get; set; } = FontCatalog.DefaultKey;

    public int EditorFontSizePx { get; set; } = 18;

    public double LineSpacing { get; set; } = 1.6;

    public double ParagraphSpacingEm { get; set; } = 0.8;

    public double FirstLineIndentEm { get; set; }

    public int PageWidthPx { get; set; } = 720;

    public int InterfaceScalePercent { get; set; } = 100;

    /// <summary>Use the Atkinson Hyperlegible font for the interface (menus, panels, buttons).</summary>
    public bool AccessibleInterfaceFont { get; set; }

    public EditorPreferences Normalize()
    {
        if (!FontCatalog.IsKnown(EditorFont))
        {
            EditorFont = FontCatalog.DefaultKey;
        }

        EditorFontSizePx = Math.Clamp(EditorFontSizePx, 12, 36);
        LineSpacing = Math.Round(Math.Clamp(LineSpacing, 1.0, 3.0), 2);
        ParagraphSpacingEm = Math.Round(Math.Clamp(ParagraphSpacingEm, 0, 3), 2);
        FirstLineIndentEm = Math.Round(Math.Clamp(FirstLineIndentEm, 0, 4), 2);
        PageWidthPx = Math.Clamp(PageWidthPx, 480, 1600);
        InterfaceScalePercent = Math.Clamp(InterfaceScalePercent, 80, 160);
        return this;
    }

    public EditorPreferences Clone() => (EditorPreferences)MemberwiseClone();
}

/// <summary>Loads and saves a user's preferences. Takes the user id explicitly because the shared session service calls it.</summary>
public sealed class PreferencesService(IAppDbContext db)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { Converters = { new JsonStringEnumConverter() } };

    public async Task<EditorPreferences> GetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var json = await db.UserPreferences.AsNoTracking().Where(p => p.OwnerId == userId)
            .Select(p => p.Json).FirstOrDefaultAsync(cancellationToken);
        return Deserialize(json);
    }

    public async Task SaveAsync(Guid userId, EditorPreferences preferences, CancellationToken cancellationToken = default)
    {
        var row = await db.UserPreferences.FirstOrDefaultAsync(p => p.OwnerId == userId, cancellationToken);
        if (row is null)
        {
            row = new UserPreferences { OwnerId = userId };
            db.UserPreferences.Add(row);
        }

        row.Json = JsonSerializer.Serialize(preferences.Clone().Normalize(), JsonOptions);
        await db.SaveChangesAsync(cancellationToken);
    }

    internal static EditorPreferences Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new EditorPreferences();
        }

        try
        {
            return (JsonSerializer.Deserialize<EditorPreferences>(json, JsonOptions) ?? new EditorPreferences()).Normalize();
        }
        catch (JsonException)
        {
            return new EditorPreferences();
        }
    }
}
