namespace TomeFoundry.Domain.Manuscript;

/// <summary>
/// The text of one manuscript node, stored separately so tree queries stay light.
/// ContentJson is the editor's ProseMirror document; PlainText feeds word counts and search.
/// </summary>
public class ManuscriptContent : EntityBase
{
    public Guid NodeId { get; set; }

    public Guid ProjectId { get; set; }

    public string ContentJson { get; set; } = "";

    public string PlainText { get; set; } = "";
}
