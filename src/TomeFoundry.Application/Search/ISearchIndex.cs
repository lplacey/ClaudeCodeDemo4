namespace TomeFoundry.Application.Search;

/// <summary>
/// Full-text search over projects, manuscript, research and Story Bible content (catalog 1.14, 15.10).
/// Implemented with Lucene.NET because SQL Server LocalDB has no full-text search.
/// </summary>
public interface ISearchIndex
{
    void Upsert(SearchDocument document);

    /// <summary>Adds or replaces many documents with a single commit (used when rebuilding).</summary>
    void UpsertMany(IEnumerable<SearchDocument> documents);

    void Delete(Guid id);

    /// <summary>Removes the project and everything indexed for it.</summary>
    void DeleteProject(Guid projectId);

    /// <summary>Searches, optionally restricted to the given projects (callers pass only projects the user can view).</summary>
    IReadOnlyList<SearchHit> Search(string query, IReadOnlyCollection<Guid>? projectIds = null, int maxResults = 50, string? kind = null);
}

public sealed record SearchDocument(Guid Id, Guid ProjectId, string Kind, string Title, string Body);

/// <param name="Snippet">A short extract of the body around the first matching word (empty when only the title matched).</param>
public sealed record SearchHit(Guid Id, Guid ProjectId, string Kind, string Title, float Score, string Snippet = "");

/// <summary>The kinds of indexed content.</summary>
public static class SearchKinds
{
    public const string Project = "project";
    public const string Manuscript = "manuscript";
    public const string Research = "research";
    public const string StoryElement = "story";

    /// <summary>
    /// Bumped whenever a new kind of content is indexed. An index written by an older version is rebuilt from the
    /// database at start-up, so existing installations pick up the new content.
    /// </summary>
    public const int ContentVersion = 2;
}
