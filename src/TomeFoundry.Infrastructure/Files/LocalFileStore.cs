using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using TomeFoundry.Application;
using TomeFoundry.Application.Abstractions;

namespace TomeFoundry.Infrastructure.Files;

/// <summary>
/// File store rooted at a folder: a local path or UNC share on desktop, a mounted volume in Docker.
/// Files are written as {yyyy}/{guid}{ext}; every path is checked to stay under the root.
/// </summary>
public sealed partial class LocalFileStore : IFileStore
{
    private readonly string root;

    public LocalFileStore(IOptions<StorageOptions> options)
    {
        if (string.IsNullOrWhiteSpace(options.Value.MediaRoot))
        {
            throw new InvalidOperationException("Storage:MediaRoot is not configured.");
        }

        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Value.MediaRoot)) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
    }

    public async Task<string> SaveAsync(Stream content, string extension, CancellationToken cancellationToken = default)
    {
        if (!ExtensionPattern().IsMatch(extension))
        {
            throw new ArgumentException($"Invalid file extension '{extension}'.", nameof(extension));
        }

        var relativePath = $"{DateTime.UtcNow:yyyy}/{Guid.NewGuid():N}{extension.ToLowerInvariant()}";
        var fullPath = Resolve(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        await using var file = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await content.CopyToAsync(file, cancellationToken);
        return relativePath;
    }

    public Task<Stream?> OpenReadAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        var fullPath = Resolve(relativePath);
        Stream? stream = File.Exists(fullPath)
            ? new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true)
            : null;
        return Task.FromResult(stream);
    }

    public Task DeleteAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        var fullPath = Resolve(relativePath);
        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }

        return Task.CompletedTask;
    }

    /// <summary>Maps a stored relative path to a full path, rejecting anything that escapes the root.</summary>
    internal string Resolve(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) || relativePath.Contains(':'))
        {
            throw new ArgumentException("Invalid storage path.", nameof(relativePath));
        }

        var fullPath = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!fullPath.StartsWith(root, comparison))
        {
            throw new ArgumentException("Invalid storage path.", nameof(relativePath));
        }

        return fullPath;
    }

    [GeneratedRegex(@"^\.[A-Za-z0-9]{1,10}$")]
    private static partial Regex ExtensionPattern();
}
