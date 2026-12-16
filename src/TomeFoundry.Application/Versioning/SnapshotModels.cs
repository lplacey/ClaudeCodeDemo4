using TomeFoundry.Domain;
using TomeFoundry.Domain.Manuscript;

namespace TomeFoundry.Application.Versioning;

/// <summary>One saved version in a document's history.</summary>
public sealed record SnapshotSummary(
    Guid Id,
    ContentTarget TargetType,
    Guid TargetId,
    string Label,
    bool IsAutomatic,
    int WordCount,
    DateTimeOffset CreatedUtc);

/// <summary>A saved version with its text, for previewing before a restore.</summary>
public sealed record SnapshotDetails(
    Guid Id,
    ContentTarget TargetType,
    Guid TargetId,
    string Label,
    bool IsAutomatic,
    int WordCount,
    DateTimeOffset CreatedUtc,
    string ContentJson,
    string PlainText);

/// <summary>A manuscript item that was deleted and can still be brought back (catalog 16.17).</summary>
public sealed record DeletedItem(
    Guid Id,
    ManuscriptNodeType NodeType,
    string Title,
    int Items,
    int Words,
    DateTimeOffset DeletedUtc);
