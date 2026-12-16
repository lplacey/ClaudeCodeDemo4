namespace TomeFoundry.Domain.Research;

/// <summary>
/// Associates a research item with a chapter, scene or other manuscript item (catalog 3.16, 3.17, 7.3, 7.4).
/// An item can be linked to any number of manuscript items.
/// </summary>
public class ResearchLink : EntityBase
{
    public Guid ProjectId { get; set; }

    public Guid ResearchItemId { get; set; }

    public Guid NodeId { get; set; }
}
