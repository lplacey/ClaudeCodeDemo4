namespace TomeFoundry.Application.Abstractions;

/// <summary>Stores file bytes outside the database (local folder, UNC share, or mounted volume).</summary>
public interface IFileStore
{
    /// <summary>Saves the content and returns its path relative to the store root (forward slashes).</summary>
    Task<string> SaveAsync(Stream content, string extension, CancellationToken cancellationToken = default);

    /// <summary>Opens the file for reading, or returns null when it doesn't exist.</summary>
    Task<Stream?> OpenReadAsync(string relativePath, CancellationToken cancellationToken = default);

    Task DeleteAsync(string relativePath, CancellationToken cancellationToken = default);
}
