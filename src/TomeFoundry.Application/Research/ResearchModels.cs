using TomeFoundry.Domain.Research;

namespace TomeFoundry.Application.Research;

/// <summary>A research library entry as listed in the Research and Notes panels.</summary>
public sealed record ResearchSummary(
    Guid Id,
    Guid ProjectId,
    ResearchKind Kind,
    string Title,
    string? Url,
    Guid? MediaId,
    string? FileName,
    long SizeBytes,
    bool HasNotes,
    string Preview,
    IReadOnlyList<Guid> NodeIds,
    DateTimeOffset UpdatedUtc);

/// <summary>One research item with its notes, for the reference viewer.</summary>
public sealed record ResearchDetails(
    Guid Id,
    Guid ProjectId,
    ResearchKind Kind,
    string Title,
    string? Url,
    Guid? MediaId,
    string? FileName,
    string? ContentType,
    long SizeBytes,
    string ContentJson,
    IReadOnlyList<Guid> NodeIds,
    DateTimeOffset UpdatedUtc);
