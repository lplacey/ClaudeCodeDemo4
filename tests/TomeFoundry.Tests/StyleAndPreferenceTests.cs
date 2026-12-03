using Microsoft.Extensions.DependencyInjection;
using TomeFoundry.Application;
using TomeFoundry.Application.Preferences;
using TomeFoundry.Application.Projects;
using TomeFoundry.Application.Styles;
using TomeFoundry.Domain.Styles;

namespace TomeFoundry.Tests;

public sealed class StyleAndPreferenceTests : IClassFixture<LocalDbFixture>, IDisposable
{
    private readonly TestCurrentUser user = new();
    private readonly TempFolder storage = new();
    private readonly ServiceProvider services;

    public StyleAndPreferenceTests(LocalDbFixture database) => services = database.CreateServices(user, storage.Path);

    public void Dispose()
    {
        services.Dispose();
        storage.Dispose();
    }

    private async Task<T> Run<TService, T>(Func<TService, Task<T>> work) where TService : notnull
    {
        using var scope = services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private Task<Guid> NewProjectAsync() => Run<ProjectService, Guid>(s => s.CreateAsync(new ProjectInput { Title = "Styled" }));

    [Fact]
    public async Task NewProjectsHaveTheDefaultStyleSheet()
    {
        var projectId = await NewProjectAsync();
        var styles = await Run<StyleService, IReadOnlyList<StyleModel>>(s => s.ListAsync(projectId));

        Assert.Equal(["First Paragraph", "Indented", "Block Quote", "Centered", "Scene Break", "Letter"],
            styles.Where(s => s.Kind == StyleKind.Paragraph).Select(s => s.Name));
        Assert.Equal(["Emphasis", "Strong", "Foreign Word", "Thought", "Small Caps"],
            styles.Where(s => s.Kind == StyleKind.Character).Select(s => s.Name));
    }

    [Fact]
    public async Task CreatesUpdatesAndDeletesStyles()
    {
        var projectId = await NewProjectAsync();
        var id = await Run<StyleService, Guid>(s => s.SaveAsync(projectId, null, new StyleInput
        {
            Name = "Chapter Opening", Kind = StyleKind.Paragraph, FontKey = "garamond", FontSizePt = 14, SmallCaps = true,
            Alignment = TextAlignment.Center, SpaceAfterEm = 2, Color = "#7A1F1F",
        }));
        await Run<StyleService, Guid>(s => s.SaveAsync(projectId, id, new StyleInput { Name = "Chapter Opener", Kind = StyleKind.Paragraph, Bold = true }));

        var saved = (await Run<StyleService, IReadOnlyList<StyleModel>>(s => s.ListAsync(projectId))).Single(s => s.Id == id);
        Assert.Equal(("Chapter Opener", true, null, (TextAlignment?)null), (saved.Name, saved.Bold, saved.FontKey, saved.Alignment));

        await Run<StyleService, int>(async s => { await s.DeleteAsync(projectId, id); return 0; });
        Assert.DoesNotContain(await Run<StyleService, IReadOnlyList<StyleModel>>(s => s.ListAsync(projectId)), s => s.Id == id);
    }

    [Fact]
    public async Task CharacterStylesDropParagraphOnlySettings()
    {
        var projectId = await NewProjectAsync();
        var id = await Run<StyleService, Guid>(s => s.SaveAsync(projectId, null, new StyleInput
        {
            Name = "Shout", Kind = StyleKind.Character, Bold = true, Alignment = TextAlignment.Right, FirstLineIndentEm = 3,
        }));

        var saved = (await Run<StyleService, IReadOnlyList<StyleModel>>(s => s.ListAsync(projectId))).Single(s => s.Id == id);
        Assert.True(saved.Bold);
        Assert.Null(saved.Alignment);
        Assert.Null(saved.FirstLineIndentEm);
    }

    [Theory]
    [InlineData("Emphasis", null, null)]          // duplicate name for the same kind
    [InlineData("Red", "red", null)]               // colours must be #RRGGBB
    [InlineData("Weird font", null, "comic-neue")] // unknown font
    [InlineData(" ", null, null)]                  // name required
    public async Task RejectsInvalidStyles(string name, string? color, string? font)
    {
        var projectId = await NewProjectAsync();
        await Assert.ThrowsAsync<AppValidationException>(() => Run<StyleService, Guid>(s => s.SaveAsync(projectId, null,
            new StyleInput { Name = name, Kind = StyleKind.Character, Color = color, FontKey = font })));
    }

    [Fact]
    public async Task PreferencesDefaultRoundTripAndClamp()
    {
        var defaults = await Run<PreferencesService, EditorPreferences>(s => s.GetAsync(user.UserId));
        Assert.Equal((AppTheme.System, EditorTheme.Paper, "literata", 18), (defaults.Theme, defaults.EditorTheme, defaults.EditorFont, defaults.EditorFontSizePx));

        await Run<PreferencesService, int>(async s =>
        {
            await s.SaveAsync(user.UserId, new EditorPreferences
            {
                Theme = AppTheme.Dark, EditorTheme = EditorTheme.Sepia, EditorFont = "opendyslexic",
                EditorFontSizePx = 99, LineSpacing = 0.2, PageWidthPx = 900, AccessibleInterfaceFont = true,
            });
            return 0;
        });

        var saved = await Run<PreferencesService, EditorPreferences>(s => s.GetAsync(user.UserId));
        Assert.Equal((AppTheme.Dark, EditorTheme.Sepia, "opendyslexic", 36, 1.0, 900, true),
            (saved.Theme, saved.EditorTheme, saved.EditorFont, saved.EditorFontSizePx, saved.LineSpacing, saved.PageWidthPx, saved.AccessibleInterfaceFont));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("garbage")]
    [InlineData("""{"EditorFont":"wingdings","Theme":"Neon"}""")]
    public void BadPreferenceJsonFallsBackToDefaults(string? json)
    {
        var prefs = PreferencesService.Deserialize(json);
        Assert.Equal("literata", prefs.EditorFont);
        Assert.Equal(AppTheme.System, prefs.Theme);
    }
}
