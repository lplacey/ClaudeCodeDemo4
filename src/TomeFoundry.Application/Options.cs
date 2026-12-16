namespace TomeFoundry.Application;

public enum HostingMode
{
    Cloud,
    Desktop,
}

/// <summary>Bound from the "Hosting" configuration section.</summary>
public class HostingOptions
{
    public const string Section = "Hosting";

    public HostingMode Mode { get; set; } = HostingMode.Cloud;
}

/// <summary>
/// Bound from the "Backup" configuration section. Automatic backups (catalog 16.5) run in the desktop edition; the
/// Docker edition is backed up from the host (deploy/linux/backup.sh, or the NAS's own snapshots).
/// </summary>
public class BackupOptions
{
    public const string Section = "Backup";

    /// <summary>The JSON file holding the writer's backup settings and the last run.</summary>
    public string SettingsPath { get; set; } = "";

    /// <summary>Where backups go until the writer picks a folder.</summary>
    public string DefaultFolder { get; set; } = "";
}

/// <summary>Bound from the "Storage" configuration section.</summary>
public class StorageOptions
{
    public const string Section = "Storage";

    /// <summary>Root for images and other files. May be a local folder, a UNC share, or a mounted volume.</summary>
    public string MediaRoot { get; set; } = "";

    /// <summary>Root for the search index. Must be local disk (not a network share) because of file locking.</summary>
    public string IndexRoot { get; set; } = "";

    /// <summary>Largest image upload (covers, research images).</summary>
    public long MaxUploadBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>Largest research file (PDFs and other attachments).</summary>
    public long MaxAttachmentBytes { get; set; } = 100 * 1024 * 1024;

    /// <summary>Largest file accepted for import (a zipped Scrivener project can be large).</summary>
    public long MaxImportBytes { get; set; } = 250 * 1024 * 1024;
}
