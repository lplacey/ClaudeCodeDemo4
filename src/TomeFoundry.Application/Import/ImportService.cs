using Microsoft.Extensions.Options;
using TomeFoundry.Application.Authorization;
using TomeFoundry.Application.Formats;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Application.Projects;
using TomeFoundry.Application.Research;

namespace TomeFoundry.Application.Import;

public sealed record ImportFormat(string Name, IReadOnlyList<string> Extensions);

/// <summary>
/// Imports Word, Markdown, plain-text and Scrivener files (catalog 1.15, 16.8–16.11, 16.19), either as a new project or
/// into an existing one. The whole file is read and converted before anything is saved.
/// </summary>
public sealed class ImportService(
    IEnumerable<IManuscriptImporter> importers,
    IProjectAuthorizer authorizer,
    ProjectService projects,
    ManuscriptService manuscript,
    ResearchService research,
    IOptions<StorageOptions> storageOptions)
{
    public IReadOnlyList<ImportFormat> Formats { get; } = importers.Select(i => new ImportFormat(i.Name, i.Extensions)).ToList();

    public async Task<ImportResult> ImportAsNewProjectAsync(
        Stream content, string fileName, ImportOptions? options = null, CancellationToken cancellationToken = default)
    {
        var imported = await ReadAsync(content, fileName, options ?? new ImportOptions(), cancellationToken);
        var title = string.IsNullOrWhiteSpace(imported.Title) ? Path.GetFileNameWithoutExtension(fileName) : imported.Title;
        var input = new ProjectInput
        {
            Title = Clip(string.IsNullOrWhiteSpace(title) ? "Imported project" : title.Trim(), 200),
            Author = string.IsNullOrWhiteSpace(imported.Author) ? null : Clip(imported.Author.Trim(), 200),
            Status = ProjectStatusFor(imported),
        };
        var projectId = await projects.CreateAsync(input, cancellationToken, withDefaultManuscript: false);
        return await SaveAsync(projectId, imported, cancellationToken);
    }

    /// <summary>Adds the file's chapters to the end of an existing project's manuscript (and its pages to front/back matter).</summary>
    public async Task<ImportResult> ImportIntoProjectAsync(
        Guid projectId, Stream content, string fileName, ImportOptions? options = null, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.Edit, cancellationToken);
        var imported = await ReadAsync(content, fileName, options ?? new ImportOptions(), cancellationToken);
        return await SaveAsync(projectId, imported, cancellationToken);
    }

    internal IManuscriptImporter? FindImporter(string fileName)
    {
        var name = fileName.ToLowerInvariant();
        return importers.FirstOrDefault(i => i.Extensions.Any(e => name.EndsWith(e, StringComparison.Ordinal)));
    }

    private async Task<ImportedManuscript> ReadAsync(Stream content, string fileName, ImportOptions options, CancellationToken cancellationToken)
    {
        var importer = FindImporter(fileName) ?? throw new AppValidationException(
            $"“{Path.GetFileName(fileName)}” can't be imported. Choose a {string.Join(", ", Formats.Select(f => $"{f.Name} ({string.Join(" ", f.Extensions)})"))} file.");

        // Importers need a seekable stream (Word and zip files are read randomly), so buffer the upload to disk.
        await using var buffer = new FileStream(
            Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        var maxBytes = storageOptions.Value.MaxImportBytes;
        var chunk = new byte[81920];
        long total = 0;
        int read;
        while ((read = await content.ReadAsync(chunk, cancellationToken)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new AppValidationException($"The file is larger than the {maxBytes / (1024 * 1024)} MB import limit.");
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }

        if (total == 0)
        {
            throw new AppValidationException("The file is empty.");
        }

        buffer.Position = 0;
        ImportedManuscript imported;
        try
        {
            imported = await importer.ReadAsync(buffer, fileName, options, cancellationToken);
        }
        catch (Exception ex) when (ex is not (AppValidationException or OperationCanceledException or OutOfMemoryException))
        {
            // Damaged or unexpected files: report them without the technical detail.
            throw new AppValidationException($"“{Path.GetFileName(fileName)}” couldn't be read as a {importer.Name}. It may be damaged or in an unsupported version.");
        }

        if (!imported.AllNodes().Any() && imported.Research.Count == 0)
        {
            throw new AppValidationException("The file doesn't contain any text to import.");
        }

        return imported;
    }

    private async Task<ImportResult> SaveAsync(Guid projectId, ImportedManuscript imported, CancellationToken cancellationToken)
    {
        var ids = await manuscript.AddImportedAsync(projectId, imported, cancellationToken);
        var researchCount = await research.AddImportedAsync(projectId, imported, ids, cancellationToken);
        var documents = imported.AllNodes().ToList();
        var first = documents.FirstOrDefault(n => n.Type == Domain.Manuscript.ManuscriptNodeType.Scene)
            ?? documents.FirstOrDefault(n => n.Type == Domain.Manuscript.ManuscriptNodeType.Chapter)
            ?? documents.FirstOrDefault();
        var words = documents.Sum(n => WordCounter.Words(Pm.PlainText(n.Blocks)));
        return new ImportResult(
            projectId,
            first is not null && ids.TryGetValue(first, out var firstId) ? firstId : null,
            documents.Count,
            words,
            researchCount,
            imported.Warnings.Distinct().ToList());
    }

    private static Domain.Projects.ProjectStatus ProjectStatusFor(ImportedManuscript imported) =>
        imported.Body.Count > 0 ? Domain.Projects.ProjectStatus.Drafting : Domain.Projects.ProjectStatus.Planning;

    private static string Clip(string value, int maxLength) => value.Length <= maxLength ? value : value[..maxLength];
}
