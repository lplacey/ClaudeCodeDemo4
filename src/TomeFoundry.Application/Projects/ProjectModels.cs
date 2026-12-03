using System.ComponentModel.DataAnnotations;
using TomeFoundry.Domain.Projects;

namespace TomeFoundry.Application.Projects;

public sealed record ProjectSummary(
    Guid Id,
    string Title,
    string? Genre,
    string? Author,
    ProjectStatus Status,
    bool IsFavorite,
    bool IsArchived,
    Guid? CoverMediaId,
    ProjectRole Role,
    DateTimeOffset UpdatedUtc);

public sealed record ProjectDetails(
    Guid Id,
    string Title,
    string? Genre,
    string? Author,
    string? Description,
    ProjectStatus Status,
    bool IsFavorite,
    bool IsArchived,
    Guid? CoverMediaId,
    ProjectVisibility Visibility,
    ProjectRole Role,
    byte[] RowVersion);

/// <summary>Editable project fields (bound directly by the create/edit form).</summary>
public sealed class ProjectInput
{
    [Required(ErrorMessage = "A title is required.")]
    [MaxLength(200)]
    public string Title { get; set; } = "";

    [MaxLength(100)]
    public string? Genre { get; set; }

    [MaxLength(200)]
    public string? Author { get; set; }

    [MaxLength(4000)]
    public string? Description { get; set; }

    public ProjectStatus Status { get; set; } = ProjectStatus.Planning;

    public bool IsFavorite { get; set; }

    public bool IsArchived { get; set; }

    public static ProjectInput From(ProjectDetails details) => new()
    {
        Title = details.Title,
        Genre = details.Genre,
        Author = details.Author,
        Description = details.Description,
        Status = details.Status,
        IsFavorite = details.IsFavorite,
        IsArchived = details.IsArchived,
    };
}
