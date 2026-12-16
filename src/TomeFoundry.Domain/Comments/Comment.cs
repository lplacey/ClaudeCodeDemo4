namespace TomeFoundry.Domain.Comments;

/// <summary>
/// A comment on any content (catalog 15.25, 2.18, 10.5). Comments on a passage are anchored by a comment mark with
/// this id in the editor document; <see cref="Quote"/> keeps the passage's text for the comment list.
/// </summary>
public class Comment : EntityBase
{
    public Guid ProjectId { get; set; }

    public ContentTarget TargetType { get; set; }

    public Guid TargetId { get; set; }

    /// <summary>The commented passage when the comment was made, or null for a comment on the whole item.</summary>
    public string? Quote { get; set; }

    public string Body { get; set; } = "";

    public string AuthorName { get; set; } = "";

    public bool IsResolved { get; set; }
}
