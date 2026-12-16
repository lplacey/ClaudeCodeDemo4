namespace TomeFoundry.Domain.Goals;

/// <summary>
/// One stretch of writing in a project (catalog 11.9, 11.16). A session continues while saves keep arriving and ends
/// after a pause; <see cref="EntityBase.OwnerId"/> is the writer.
/// </summary>
public class WritingSession : EntityBase
{
    public Guid ProjectId { get; set; }

    /// <summary>The writer's calendar day when the session started, used for daily statistics.</summary>
    public DateOnly Day { get; set; }

    public DateTimeOffset StartedUtc { get; set; }

    public DateTimeOffset LastActivityUtc { get; set; }

    public int WordsAdded { get; set; }

    public int WordsRemoved { get; set; }

    public int NetWords => WordsAdded - WordsRemoved;
}
