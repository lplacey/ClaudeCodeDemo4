using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Application.Versioning;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Projects;

namespace TomeFoundry.Tests;

/// <summary>Revision history (catalog 10.8–10.10, 16.2–16.4), against LocalDB.</summary>
public sealed class SnapshotServiceTests(LocalDbFixture database) : ServiceTestBase(database), IClassFixture<LocalDbFixture>
{
    private readonly LocalDbFixture database = database;

    private async Task<(Guid Project, Guid Scene)> NewSceneAsync()
    {
        var project = await NewProjectAsync();
        var scene = (await TreeAsync(project)).Nodes.First(n => n.NodeType == ManuscriptNodeType.Scene).Id;
        return (project, scene);
    }

    private Task<IReadOnlyList<SnapshotSummary>> HistoryAsync(Guid node) => Run<SnapshotService, IReadOnlyList<SnapshotSummary>>(s => s.ListAsync(node));

    /// <summary>Makes every snapshot look older, as if the last editing session ended a while ago.</summary>
    private Task AgeSnapshotsAsync(Guid node, TimeSpan by) =>
        DbAsync(db => db.Snapshots.Where(s => s.TargetId == node).ExecuteUpdateAsync(u => u.SetProperty(s => s.CreatedUtc, s => s.CreatedUtc.AddMinutes(-by.TotalMinutes))));

    [Fact]
    public async Task ManualSnapshotsAreKeptAndRestoreKeepsTheReplacedText()
    {
        var (_, scene) = await NewSceneAsync();
        await Assert.ThrowsAsync<AppValidationException>(() => Run<SnapshotService, Guid>(s => s.TakeAsync(scene)));

        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content("first draft text")));
        var first = await Run<SnapshotService, Guid>(s => s.TakeAsync(scene, "First draft"));
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content("second draft is longer")));

        var details = await Run<SnapshotService, SnapshotDetails>(s => s.GetAsync(first));
        Assert.Equal(("First draft", "first draft text", 3, false), (details.Label, details.PlainText, details.WordCount, details.IsAutomatic));

        var result = await Run<SnapshotService, SaveResult>(s => s.RestoreAsync(first));
        Assert.Equal(3, result.WordCount);
        Assert.Contains("first draft text", (await Run<ManuscriptService, NodeContent>(s => s.GetContentAsync(scene))).ContentJson);

        var history = await HistoryAsync(scene);
        var before = history[0];
        Assert.Equal(("Before restoring “First draft”", true, 4), (before.Label, before.IsAutomatic, before.WordCount));
        Assert.Equal("second draft is longer", (await Run<SnapshotService, SnapshotDetails>(s => s.GetAsync(before.Id))).PlainText);
        Assert.Contains(history, h => h.Id == first);
    }

    [Fact]
    public async Task AutosaveKeepsTheTextFromBeforeEachEditingSession()
    {
        var (_, scene) = await NewSceneAsync();
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content("one")));
        Assert.Empty(await HistoryAsync(scene)); // there was nothing to keep before the first save

        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content("one two")));
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content("one two three")));
        var auto = Assert.Single(await HistoryAsync(scene));
        Assert.Equal(("Before editing", true, 1), (auto.Label, auto.IsAutomatic, auto.WordCount));

        // An hour later the next save keeps the text as it was then.
        await AgeSnapshotsAsync(scene, TimeSpan.FromMinutes(61));
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content("one two three four")));
        var history = await HistoryAsync(scene);
        Assert.Equal([3, 1], history.Select(h => h.WordCount));

        // Saving the same text again doesn't take one.
        await AgeSnapshotsAsync(scene, TimeSpan.FromMinutes(61));
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content("one two three four")));
        Assert.Equal(2, (await HistoryAsync(scene)).Count);
    }

    [Fact]
    public async Task OnlyTheNewestAutomaticSnapshotsAreKept()
    {
        var (_, scene) = await NewSceneAsync();
        for (var i = 0; i < ContentHistory.MaxAutomatic + 3; i++)
        {
            await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content($"version {i}")));
            await AgeSnapshotsAsync(scene, TimeSpan.FromHours(2));
        }

        await Run<SnapshotService, Guid>(s => s.TakeAsync(scene, "Mine"));
        var history = await HistoryAsync(scene);
        Assert.Equal(ContentHistory.MaxAutomatic, history.Count(h => h.IsAutomatic));
        Assert.Single(history, h => !h.IsAutomatic);
        Assert.Equal("version 26", (await Run<SnapshotService, SnapshotDetails>(s => s.GetAsync(history.First(h => h.IsAutomatic).Id))).PlainText);
    }

    [Fact]
    public async Task SnapshotContentIsInSqlServersCompressFormat()
    {
        var (_, scene) = await NewSceneAsync();
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content("compressed words")));
        var id = await Run<SnapshotService, Guid>(s => s.TakeAsync(scene));

        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT CAST(DECOMPRESS(Content) AS varchar(max)) FROM Snapshots WHERE Id = @id", connection);
        command.Parameters.AddWithValue("@id", id);
        var json = (string)(await command.ExecuteScalarAsync())!;
        Assert.Contains("compressed words", json);
    }

    [Fact]
    public async Task TakeAllKeepsEveryDocumentUnderAnItem()
    {
        var (project, scene) = await NewSceneAsync();
        var tree = await TreeAsync(project);
        var chapter = tree.Nodes.First(n => n.NodeType == ManuscriptNodeType.Chapter).Id;
        var scene2 = await Run<ManuscriptService, Guid>(s => s.CreateAsync(project, ManuscriptNodeType.Scene, chapter));
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content("a")));
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene2, Content("b")));

        Assert.Equal(2, await Run<SnapshotService, int>(s => s.TakeAllAsync(tree.Section(ManuscriptNodeType.Body).Id, "Before revision")));
        Assert.Equal("Before revision", Assert.Single(await HistoryAsync(scene2)).Label);
    }

    [Fact]
    public async Task ViewersCanReadHistoryButNotChangeIt()
    {
        var (project, scene) = await NewSceneAsync();
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content("text")));
        var id = await Run<SnapshotService, Guid>(s => s.TakeAsync(scene));
        var viewer = await AddMemberAsync(project, ProjectRole.Viewer);

        Assert.Single(await Run<SnapshotService, IReadOnlyList<SnapshotSummary>>(s => s.ListAsync(scene), viewer));
        await Assert.ThrowsAsync<ForbiddenException>(() => Run<SnapshotService, SaveResult>(s => s.RestoreAsync(id), viewer));
        await Assert.ThrowsAsync<ForbiddenException>(() => Run<SnapshotService>(s => s.DeleteAsync(id), viewer));
        await Assert.ThrowsAsync<NotFoundException>(() => Run<SnapshotService, IReadOnlyList<SnapshotSummary>>(s => s.ListAsync(scene), Guid.NewGuid()));

        await Run<SnapshotService>(s => s.DeleteAsync(id));
        Assert.Empty(await HistoryAsync(scene));
    }
}
