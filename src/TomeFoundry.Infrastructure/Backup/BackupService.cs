using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TomeFoundry.Application;
using TomeFoundry.Infrastructure.Persistence;
using TomeFoundry.Infrastructure.Search;

namespace TomeFoundry.Infrastructure.Backup;

/// <summary>The writer's backup choices and the outcome of the last run, kept in a JSON file next to the app's data.</summary>
public sealed class BackupSettings
{
    public bool Enabled { get; set; } = true;

    public string Folder { get; set; } = "";

    public int IntervalHours { get; set; } = 24;

    /// <summary>How many automatic and manual backups to keep; older ones are deleted. Backups made before a restore are kept.</summary>
    public int Keep { get; set; } = 7;

    public DateTimeOffset? LastBackupUtc { get; set; }

    public string? LastError { get; set; }
}

public sealed record BackupFile(string Path, string Name, long SizeBytes, DateTimeOffset CreatedUtc, bool BeforeRestore);

public sealed record RestoreResult(string RestoredFrom, string SafetyBackup, int MediaFilesRestored, DateTimeOffset BackupCreatedUtc);

/// <summary>
/// Desktop backups (catalog 16.5, 16.7): one zip with a SQL Server <c>BACKUP DATABASE</c> file and the media files.
/// The search index isn't included because it is rebuilt from the database after a restore.
/// Restoring first backs up the current data, then replaces the database and adds back any missing media files.
/// </summary>
public sealed class BackupService(
    IConfiguration configuration,
    IOptions<BackupOptions> backupOptions,
    IOptions<StorageOptions> storageOptions,
    IServiceScopeFactory scopeFactory,
    LuceneSearchIndex searchIndex,
    TimeProvider clock,
    ILogger<BackupService> logger)
{
    public const string Extension = ".zip";
    private const int FormatVersion = 1;
    private const string DatabaseEntry = "database.bak";
    private const string ManifestEntry = "manifest.json";
    private const string MediaPrefix = "media/";
    private const string BeforeRestoreSuffix = "-before-restore";

    /// <summary>One backup or restore at a time, whether started by the writer or the schedule.</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static string FilePrefix => $"{AppInfo.Id}-backup-";

    // ---------------------------------------------------------------- settings

    public BackupSettings GetSettings()
    {
        var path = SettingsPath();
        BackupSettings? settings = null;
        if (File.Exists(path))
        {
            try
            {
                settings = JsonSerializer.Deserialize<BackupSettings>(File.ReadAllText(path), Json);
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                logger.LogWarning(ex, "Backup settings couldn't be read; using the defaults.");
            }
        }

        settings ??= new BackupSettings();
        if (string.IsNullOrWhiteSpace(settings.Folder))
        {
            settings.Folder = backupOptions.Value.DefaultFolder;
        }

        return settings;
    }

    /// <summary>Saves the writer's choices, keeping the record of the last run.</summary>
    public void SaveSettings(bool enabled, string folder, int intervalHours, int keep)
    {
        var full = ValidateFolder(folder);
        if (intervalHours is < 1 or > 24 * 30)
        {
            throw new AppValidationException("Back up at least once a month and at most every hour.");
        }

        if (keep is < 1 or > 100)
        {
            throw new AppValidationException("Keep between 1 and 100 backups.");
        }

        var settings = GetSettings();
        settings.Enabled = enabled;
        settings.Folder = full;
        settings.IntervalHours = intervalHours;
        settings.Keep = keep;
        WriteSettings(settings);
    }

    /// <summary>True when automatic backups are on and the last one is older than the interval.</summary>
    public bool IsDue()
    {
        var settings = GetSettings();
        return settings.Enabled
            && (settings.LastBackupUtc is not { } last || clock.GetUtcNow() - last >= TimeSpan.FromHours(settings.IntervalHours));
    }

    // ---------------------------------------------------------------- backing up

    /// <summary>Backups in the chosen folder, newest first.</summary>
    public IReadOnlyList<BackupFile> List()
    {
        var folder = GetSettings().Folder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return [];
        }

        return new DirectoryInfo(folder).GetFiles(FilePrefix + "*" + Extension)
            .OrderByDescending(f => f.Name, StringComparer.Ordinal)
            .Select(f => new BackupFile(f.FullName, f.Name, f.Length, f.CreationTimeUtc, f.Name.Contains(BeforeRestoreSuffix, StringComparison.Ordinal)))
            .ToList();
    }

    /// <summary>Backs up now into the chosen folder and removes backups beyond the number to keep.</summary>
    public async Task<BackupFile> RunAsync(CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            var settings = GetSettings();
            try
            {
                var file = await CreateAsync(ValidateFolder(settings.Folder), "", cancellationToken);
                settings.LastBackupUtc = clock.GetUtcNow();
                settings.LastError = null;
                WriteSettings(settings);
                Prune(settings);
                return file;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                settings.LastError = ex.Message;
                WriteSettings(settings);
                throw ex is AppValidationException ? ex : new AppValidationException($"The backup failed: {ex.Message}");
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    // ---------------------------------------------------------------- restoring

    /// <summary>
    /// Replaces the current data with a backup. The current data is backed up first (kept as "…-before-restore"),
    /// so a restore can be undone by restoring that file.
    /// </summary>
    public async Task<RestoreResult> RestoreAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            throw new NotFoundException("The backup file doesn't exist.");
        }

        await Gate.WaitAsync(cancellationToken);
        var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"{AppInfo.Id}-restore-{Guid.NewGuid():N}"));
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var manifest = ReadManifest(zip);
            var bak = Path.Combine(temp.FullName, DatabaseEntry);
            zip.GetEntry(DatabaseEntry)!.ExtractToFile(bak);

            var settings = GetSettings();
            var safety = await CreateAsync(ValidateFolder(settings.Folder), BeforeRestoreSuffix, cancellationToken);
            await RestoreDatabaseAsync(bak, cancellationToken);

            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                // A backup from an older version is brought up to date.
                var db = scope.ServiceProvider.GetRequiredService<TomeFoundryDbContext>();
                await db.Database.MigrateAsync(cancellationToken);
                var media = RestoreMedia(zip);
                await SearchIndexRebuilder.RebuildAsync(db, searchIndex, cancellationToken);
                logger.LogInformation("Restored {Backup} (media files added: {Media}).", path, media);
                return new RestoreResult(path, safety.Path, media, manifest.CreatedUtc);
            }
        }
        finally
        {
            Gate.Release();
            try
            {
                temp.Delete(recursive: true);
            }
            catch (IOException)
            {
                // Best effort.
            }
        }
    }

    // ---------------------------------------------------------------- internals

    private async Task<BackupFile> CreateAsync(string folder, string suffix, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(folder);
        var now = clock.GetUtcNow();
        var name = $"{FilePrefix}{now.ToLocalTime():yyyyMMdd-HHmmss}{suffix}{Extension}";
        var zipPath = Path.Combine(folder, name);
        for (var i = 2; File.Exists(zipPath); i++)
        {
            zipPath = Path.Combine(folder, $"{FilePrefix}{now.ToLocalTime():yyyyMMdd-HHmmss}-{i}{suffix}{Extension}");
        }

        // SQL Server writes the .bak itself, so it goes to a folder its process can write to: the temp folder of the
        // same Windows user, as LocalDB runs as the signed-in user.
        var bak = Path.Combine(Path.GetTempPath(), $"{AppInfo.Id}-{Guid.NewGuid():N}.bak");
        try
        {
            var database = DatabaseName();
            await using (var connection = new SqlConnection(ConnectionString()))
            {
                await connection.OpenAsync(cancellationToken);
                await using var command = connection.CreateCommand();
                command.CommandTimeout = 0;
                command.CommandText = $"BACKUP DATABASE {Quote(database)} TO DISK = @path WITH INIT, FORMAT, COPY_ONLY, NAME = @name";
                command.Parameters.AddWithValue("@path", bak);
                command.Parameters.AddWithValue("@name", $"{AppInfo.Name} backup");
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            string? migration;
            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TomeFoundryDbContext>();
                migration = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).LastOrDefault();
            }

            var partial = zipPath + ".partial";
            await using (var stream = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var manifest = new BackupManifest(FormatVersion, AppInfo.Name, now, database, migration);
                await using (var entry = zip.CreateEntry(ManifestEntry).Open())
                {
                    await JsonSerializer.SerializeAsync(entry, manifest, Json, cancellationToken);
                }

                zip.CreateEntryFromFile(bak, DatabaseEntry, CompressionLevel.Optimal);
                var mediaRoot = Path.GetFullPath(storageOptions.Value.MediaRoot);
                if (Directory.Exists(mediaRoot))
                {
                    foreach (var file in Directory.EnumerateFiles(mediaRoot, "*", SearchOption.AllDirectories))
                    {
                        var relative = Path.GetRelativePath(mediaRoot, file).Replace('\\', '/');
                        // Images are already compressed; storing them avoids wasted work.
                        zip.CreateEntryFromFile(file, MediaPrefix + relative, CompressionLevel.NoCompression);
                    }
                }
            }

            File.Move(partial, zipPath);
            var info = new FileInfo(zipPath);
            logger.LogInformation("Backed up to {Path} ({Size} bytes).", zipPath, info.Length);
            return new BackupFile(info.FullName, info.Name, info.Length, now, suffix == BeforeRestoreSuffix);
        }
        finally
        {
            File.Delete(bak);
            File.Delete(zipPath + ".partial");
        }
    }

    private async Task RestoreDatabaseAsync(string bak, CancellationToken cancellationToken)
    {
        var database = DatabaseName();
        var master = new SqlConnectionStringBuilder(ConnectionString()) { InitialCatalog = "master" }.ConnectionString;
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync(cancellationToken);

        // The backup's logical file names, and where this database's files live now: a backup made on another PC
        // (or by another Windows user) has different paths, so the files are moved onto the current ones.
        var logical = new List<(string Name, string Type)>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "RESTORE FILELISTONLY FROM DISK = @path";
            command.Parameters.AddWithValue("@path", bak);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                logical.Add((reader.GetString(reader.GetOrdinal("LogicalName")), reader.GetString(reader.GetOrdinal("Type"))));
            }
        }

        var physical = new List<(string Type, string Path)>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT type_desc, physical_name FROM sys.master_files WHERE database_id = DB_ID(@db)";
            command.Parameters.AddWithValue("@db", database);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                physical.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        var moves = new List<string>();
        await using var restore = connection.CreateCommand();
        restore.CommandTimeout = 0;
        restore.Parameters.AddWithValue("@path", bak);
        for (var i = 0; i < logical.Count; i++)
        {
            var (name, type) = logical[i];
            var target = physical.FirstOrDefault(p => p.Type == (type == "L" ? "LOG" : "ROWS")).Path;
            if (target is null)
            {
                continue;
            }

            if (logical.Take(i).Any(l => l.Type == type))
            {
                // More than one file of a kind (not something this app creates): keep it beside the first.
                target = Path.Combine(Path.GetDirectoryName(target)!, $"{Path.GetFileNameWithoutExtension(target)}_{i}{Path.GetExtension(target)}");
            }

            moves.Add($"MOVE @l{i} TO @p{i}");
            restore.Parameters.AddWithValue($"@l{i}", name);
            restore.Parameters.AddWithValue($"@p{i}", target);
        }

        var quoted = Quote(database);
        await using (var single = connection.CreateCommand())
        {
            single.CommandText = $"IF DB_ID(@db) IS NOT NULL ALTER DATABASE {quoted} SET SINGLE_USER WITH ROLLBACK IMMEDIATE";
            single.Parameters.AddWithValue("@db", database);
            await single.ExecuteNonQueryAsync(cancellationToken);
        }

        try
        {
            restore.CommandText = $"RESTORE DATABASE {quoted} FROM DISK = @path WITH REPLACE{(moves.Count > 0 ? ", " + string.Join(", ", moves) : "")}";
            await restore.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            await using var multi = connection.CreateCommand();
            multi.CommandText = $"IF DB_ID(@db) IS NOT NULL ALTER DATABASE {quoted} SET MULTI_USER";
            multi.Parameters.AddWithValue("@db", database);
            await multi.ExecuteNonQueryAsync(CancellationToken.None);

            // Pooled connections to the old database were closed by the restore.
            SqlConnection.ClearAllPools();
        }
    }

    /// <summary>Adds back media files that are missing; files already present are left alone.</summary>
    private int RestoreMedia(ZipArchive zip)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(storageOptions.Value.MediaRoot)) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var count = 0;
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith(MediaPrefix, StringComparison.Ordinal) && e.Name.Length > 0))
        {
            var target = Path.GetFullPath(Path.Combine(root, entry.FullName[MediaPrefix.Length..].Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(root, comparison) || File.Exists(target))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target);
            count++;
        }

        return count;
    }

    private static BackupManifest ReadManifest(ZipArchive zip)
    {
        var entry = zip.GetEntry(ManifestEntry);
        BackupManifest? manifest = null;
        if (entry is not null && zip.GetEntry(DatabaseEntry) is not null)
        {
            try
            {
                using var stream = entry.Open();
                manifest = JsonSerializer.Deserialize<BackupManifest>(stream, Json);
            }
            catch (JsonException)
            {
            }
        }

        if (manifest is null)
        {
            throw new AppValidationException($"This isn't a {AppInfo.Name} backup.");
        }

        if (manifest.Format > FormatVersion)
        {
            throw new AppValidationException($"This backup was made by a newer version of {AppInfo.Name}. Update the app to restore it.");
        }

        return manifest;
    }

    private void Prune(BackupSettings settings)
    {
        foreach (var old in List().Where(b => !b.BeforeRestore).Skip(settings.Keep))
        {
            try
            {
                File.Delete(old.Path);
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "Couldn't delete the old backup {Path}.", old.Path);
            }
        }
    }

    private static string ValidateFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder.Trim()))
        {
            throw new AppValidationException("Choose a full folder path for backups, for example C:\\Users\\you\\Documents\\Backups.");
        }

        var full = Path.GetFullPath(folder.Trim());
        try
        {
            Directory.CreateDirectory(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AppValidationException($"The backup folder can't be used: {ex.Message}");
        }

        return full;
    }

    private void WriteSettings(BackupSettings settings)
    {
        var path = SettingsPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(settings, Json));
    }

    private string SettingsPath() =>
        string.IsNullOrWhiteSpace(backupOptions.Value.SettingsPath)
            ? throw new InvalidOperationException("Backup:SettingsPath is not configured.")
            : backupOptions.Value.SettingsPath;

    private string ConnectionString() => configuration.GetConnectionString("Default")!;

    private string DatabaseName() =>
        new SqlConnectionStringBuilder(ConnectionString()).InitialCatalog is { Length: > 0 } name
            ? name
            : throw new InvalidOperationException("The connection string doesn't name a database.");

    private static string Quote(string name) => "[" + name.Replace("]", "]]") + "]";

    private sealed record BackupManifest(int Format, string App, DateTimeOffset CreatedUtc, string Database, string? Migration);
}
