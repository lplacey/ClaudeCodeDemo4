using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Authorization;
using TomeFoundry.Domain.Media;

namespace TomeFoundry.Application.Media;

public sealed record MediaContent(Stream Content, string ContentType, string FileName)
{
    /// <summary>Only recognised images and PDFs are shown in the browser; anything else is always downloaded.</summary>
    public bool CanShowInline => MediaService.IsInlineType(ContentType);
}

/// <summary>Validates uploads, writes bytes to the file store, and keeps the metadata row in SQL Server.</summary>
public sealed partial class MediaService(
    IAppDbContext db,
    IFileStore fileStore,
    IProjectAuthorizer authorizer,
    ICurrentUser currentUser,
    IOptions<StorageOptions> storageOptions)
{
    public async Task<MediaAsset> SaveImageAsync(
        Guid? projectId, Stream content, string fileName, CancellationToken cancellationToken = default)
    {
        if (projectId is { } pid)
        {
            await authorizer.EnsureAsync(pid, ProjectPermission.Edit, cancellationToken);
        }

        var maxBytes = storageOptions.Value.MaxUploadBytes;
        using var buffer = new MemoryStream();
        await CopyWithLimitAsync(content, buffer, maxBytes, cancellationToken);

        // Trust the file signature, not the browser-supplied content type or extension.
        var detected = DetectImageType(buffer.GetBuffer().AsSpan(0, (int)buffer.Length))
            ?? throw new AppValidationException("Only PNG, JPEG, GIF and WebP images can be uploaded.");

        buffer.Position = 0;
        var relativePath = await fileStore.SaveAsync(buffer, detected.Extension, cancellationToken);

        var asset = new MediaAsset
        {
            ProjectId = projectId,
            OriginalFileName = Path.GetFileName(fileName),
            ContentType = detected.ContentType,
            SizeBytes = buffer.Length,
            RelativePath = relativePath,
        };
        db.MediaAssets.Add(asset);
        await db.SaveChangesAsync(cancellationToken);
        return asset;
    }

    /// <summary>
    /// Saves a file for the research library (catalog 7.7, 7.10, 7.11). Images and PDFs are recognised by their
    /// signature; anything else is stored as an opaque download that is never shown inline.
    /// </summary>
    public async Task<MediaAsset> SaveFileAsync(Guid projectId, Stream content, string fileName, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.Edit, cancellationToken);

        // Buffer to a temporary file: attachments can be far larger than images.
        await using var buffer = new FileStream(
            Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        await CopyWithLimitAsync(content, buffer, storageOptions.Value.MaxAttachmentBytes, cancellationToken);
        buffer.Position = 0;
        var head = new byte[16];
        var read = await buffer.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, cancellationToken);
        var detected = DetectFileType(head.AsSpan(0, read), fileName);

        buffer.Position = 0;
        var relativePath = await fileStore.SaveAsync(buffer, detected.Extension, cancellationToken);
        var asset = new MediaAsset
        {
            ProjectId = projectId,
            OriginalFileName = Clip(Path.GetFileName(fileName), 260),
            ContentType = detected.ContentType,
            SizeBytes = buffer.Length,
            RelativePath = relativePath,
        };
        db.MediaAssets.Add(asset);
        await db.SaveChangesAsync(cancellationToken);
        return asset;
    }

    /// <summary>Opens a media file the current user may view, or returns null (not found or not permitted).</summary>
    public async Task<MediaContent?> OpenAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var asset = await db.MediaAssets.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, cancellationToken);
        if (asset is null)
        {
            return null;
        }

        var allowed = asset.ProjectId is { } pid
            ? await authorizer.HasPermissionAsync(pid, ProjectPermission.View, cancellationToken)
            : asset.OwnerId == currentUser.UserId;
        if (!allowed)
        {
            return null;
        }

        var stream = await fileStore.OpenReadAsync(asset.RelativePath, cancellationToken);
        return stream is null ? null : new MediaContent(stream, asset.ContentType, asset.OriginalFileName);
    }

    /// <summary>Soft-deletes the metadata row and removes the file. Callers authorize against the owning project.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var asset = await db.MediaAssets.FirstOrDefaultAsync(m => m.Id == id, cancellationToken);
        if (asset is null)
        {
            return;
        }

        db.MediaAssets.Remove(asset);
        await db.SaveChangesAsync(cancellationToken);
        await fileStore.DeleteAsync(asset.RelativePath, cancellationToken);
    }

    public const string OctetStream = "application/octet-stream";

    public static bool IsInlineType(string contentType) =>
        contentType is "image/png" or "image/jpeg" or "image/gif" or "image/webp" or "application/pdf";

    internal static (string ContentType, string Extension) DetectFileType(ReadOnlySpan<byte> data, string fileName)
    {
        if (DetectImageType(data) is { } image)
        {
            return image;
        }

        if (data.StartsWith("%PDF-"u8))
        {
            return ("application/pdf", ".pdf");
        }

        var extension = Path.GetExtension(fileName);
        return (OctetStream, SafeExtension().IsMatch(extension) ? extension.ToLowerInvariant() : ".bin");
    }

    private static string Clip(string value, int maxLength) => value.Length <= maxLength ? value : value[^maxLength..];

    [GeneratedRegex(@"^\.[A-Za-z0-9]{1,10}$")]
    private static partial Regex SafeExtension();

    internal static (string ContentType, string Extension)? DetectImageType(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return ("image/png", ".png");
        }

        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            return ("image/jpeg", ".jpg");
        }

        if (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8))
        {
            return ("image/gif", ".gif");
        }

        if (data.Length >= 12 && data.StartsWith("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return ("image/webp", ".webp");
        }

        return null;
    }

    private static async Task CopyWithLimitAsync(Stream source, Stream destination, long maxBytes, CancellationToken cancellationToken)
    {
        var chunk = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(chunk, cancellationToken)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new AppValidationException($"The file is larger than the {maxBytes / (1024 * 1024)} MB limit.");
            }

            await destination.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }

        if (total == 0)
        {
            throw new AppValidationException("The file is empty.");
        }
    }
}
