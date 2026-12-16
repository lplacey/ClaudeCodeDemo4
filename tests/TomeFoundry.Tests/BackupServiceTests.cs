using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using TomeFoundry.Application;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Application.Projects;
using TomeFoundry.Application.Search;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Infrastructure.Backup;

namespace TomeFoundry.Tests;

/// <summary>Desktop backups and restores (catalog 16.5, 16.7) with real BACKUP/RESTORE DATABASE against LocalDB.</summary>
public sealed class BackupServiceTests(LocalDbFixture database) : ServiceTestBase(database), IClassFixture<LocalDbFixture>
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private T Backups<T>(Func<BackupService, T> work)
    {
        using var scope = Services.CreateScope();
        return work(scope.ServiceProvider.GetRequiredService<BackupService>());
    }

    [Fact]
    public async Task ABackupCanBeRestoredOverLaterChanges()
    {
        var project = await NewProjectAsync("Backed up");
        var scene = (await TreeAsync(project)).Nodes.First(n => n.NodeType == ManuscriptNodeType.Scene).Id;
        await Run<ManuscriptService>(s => s.SaveContentAsync(scene, Content("precious paragraph")));
        using (var cover = new MemoryStream(Png))
        {
            await Run<ProjectService, Guid>(s => s.SetCoverAsync(project, cover, "cover.png"));
        }

        Assert.True(Backups(b => b.IsDue()));
        var backup = await Backups(b => b.RunAsync());
        Assert.False(Backups(b => b.IsDue()));
        Assert.Equal(Path.Combine(Storage.Path, "backups"), Path.GetDirectoryName(backup.Path));
        using (var zip = ZipFile.OpenRead(backup.Path))
        {
            Assert.Contains(zip.Entries, e => e.FullName == "manifest.json");
            Assert.Contains(zip.Entries, e => e.FullName == "database.bak" && e.Length > 0);
            Assert.Single(zip.Entries, e => e.FullName.StartsWith("media/", StringComparison.Ordinal));
        }

        // Later: the project is deleted and its cover file is lost.
        await Run<ProjectService>(s => s.DeleteAsync(project));
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Storage.Path, "media"), "*", SearchOption.AllDirectories))
        {
            File.Delete(file);
        }

        var result = await Backups(b => b.RestoreAsync(backup.Path));
        Assert.Equal(1, result.MediaFilesRestored);
        Assert.True(File.Exists(result.SafetyBackup));

        var restored = await Run<ProjectService, ProjectDetails>(s => s.GetAsync(project));
        Assert.Equal("Backed up", restored.Title);
        Assert.Contains("precious paragraph", (await Run<ManuscriptService, NodeContent>(s => s.GetContentAsync(scene))).ContentJson);
        Assert.Single(await Run<SearchService, IReadOnlyList<SearchResult>>(s => s.SearchAsync("precious")));

        var listed = Backups(b => b.List());
        Assert.Equal(2, listed.Count);
        Assert.Single(listed, b => b.BeforeRestore);
    }

    [Fact]
    public async Task OldBackupsArePrunedAndSettingsAreValidated()
    {
        await NewProjectAsync();
        var folder = Path.Combine(Storage.Path, "chosen");
        Backups(b => { b.SaveSettings(enabled: false, folder, intervalHours: 12, keep: 2); return 0; });
        var settings = Backups(b => b.GetSettings());
        Assert.Equal((false, folder, 12, 2), (settings.Enabled, settings.Folder, settings.IntervalHours, settings.Keep));
        Assert.False(Backups(b => b.IsDue()));

        for (var i = 0; i < 3; i++)
        {
            await Backups(b => b.RunAsync());
        }

        Assert.Equal(2, Directory.GetFiles(folder, "*.zip").Length);

        Assert.Throws<AppValidationException>(() => Backups(b => { b.SaveSettings(true, "relative\\folder", 24, 7); return 0; }));
        Assert.Throws<AppValidationException>(() => Backups(b => { b.SaveSettings(true, folder, 0, 7); return 0; }));
        Assert.Throws<AppValidationException>(() => Backups(b => { b.SaveSettings(true, folder, 24, 0); return 0; }));

        var notABackup = Path.Combine(Storage.Path, "other.zip");
        using (ZipFile.Open(notABackup, ZipArchiveMode.Create))
        {
        }

        await Assert.ThrowsAsync<AppValidationException>(() => Backups(b => b.RestoreAsync(notABackup)));
        await Assert.ThrowsAsync<NotFoundException>(() => Backups(b => b.RestoreAsync(Path.Combine(Storage.Path, "missing.zip"))));
    }
}
