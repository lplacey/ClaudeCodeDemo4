using System.Text.Json;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Projects;
using TomeFoundry.Domain.Research;
using TomeFoundry.Domain.StoryBible;

namespace TomeFoundry.Application.Search;

/// <summary>What is indexed for each kind of content. Used by the services on every change and by the start-up rebuild.</summary>
public static class SearchDocuments
{
    public static SearchDocument ForProject(Project project) =>
        new(project.Id, project.Id, SearchKinds.Project, project.Title, Join(project.Genre, project.Author, project.Description));

    /// <summary>Sections (front matter, manuscript, back matter) have no text and aren't indexed.</summary>
    public static SearchDocument ForNode(ManuscriptNode node, string? plainText) =>
        new(node.Id, node.ProjectId, SearchKinds.Manuscript, node.Title, Join(node.Summary, plainText));

    public static SearchDocument ForResearch(ResearchItem item) =>
        new(item.Id, item.ProjectId, SearchKinds.Research, item.Title, Join(item.Url, item.PlainText));

    public static SearchDocument ForStoryElement(StoryElement element) =>
        new(element.Id, element.ProjectId, SearchKinds.StoryElement, element.Name,
            Join(element.Tagline, string.Join('\n', FieldValues(element.FieldsJson)), element.PlainText));

    private static IEnumerable<string> FieldValues(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<StoryField>>(json, JsonSerializerOptions.Web)?
                .Where(f => !string.IsNullOrWhiteSpace(f.Value))
                .Select(f => $"{f.Name}: {f.Value}") ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string Join(params string?[] parts) => string.Join('\n', parts.Where(s => !string.IsNullOrWhiteSpace(s)));

    private sealed record StoryField(string Name, string Value);
}
