namespace TomeFoundry.Domain.Templates;

/// <summary>
/// A writer's own project template (catalog 1.4), saved from an existing project. Built-in templates ship with the
/// app as JSON files and are not stored. <see cref="Json"/> uses the same format as the built-in files.
/// </summary>
public class ProjectTemplate : EntityBase
{
    public string Name { get; set; } = "";

    public string? Description { get; set; }

    public string Json { get; set; } = "";
}
