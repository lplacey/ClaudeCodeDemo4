namespace TomeFoundry.Application.Search;

/// <summary>
/// Full-text search over projects (and, from Phase 1.5, manuscript, research and Story Bible content).
/// Implemented with Lucene.NET because SQL Server LocalDB has no full-text search.
/// </summary>
public interface ISearchIndex
{
    void Upsert(SearchDocument document);

    void Delete(Guid id);

    /// <summary>Searches, optionally restricted to the given projects (callers pass only projects the user can view).</summary>
    IReadOnlyList<SearchHit> Search(string query, IReadOnlyCollection<Guid>? projectIds = null, int maxResults = 50);
}

public sealed record SearchDocument(Guid Id, Guid ProjectId, string Kind, string Title, string Body);

public sealed record SearchHit(Guid Id, Guid ProjectId, string Kind, string Title, float Score);
