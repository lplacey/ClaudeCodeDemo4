namespace TomeFoundry.Domain.Goals;

/// <summary>A to-do item for a project (catalog 11.12), optionally with a due date (11.13) and a manuscript item.</summary>
public class WritingTask : EntityBase
{
    public Guid ProjectId { get; set; }

    public string Title { get; set; } = "";

    public bool IsDone { get; set; }

    public DateOnly? DueDate { get; set; }

    public Guid? NodeId { get; set; }

    public int SortOrder { get; set; }
}
