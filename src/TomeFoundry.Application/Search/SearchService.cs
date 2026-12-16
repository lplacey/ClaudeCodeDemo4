using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Authorization;
using TomeFoundry.Application.StoryBible;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Projects;
using TomeFoundry.Domain.Research;
using TomeFoundry.Domain.StoryBible;

namespace TomeFoundry.Application.Search;

/// <summary>One quick-search result, with enough context to open and label it.</summary>
/// <param name="Location">Where it is: the parent chapter, "Research", "Characters" and so on.</param>
public sealed record SearchResult(
    Guid Id,
    Guid ProjectId,
    string ProjectTitle,
    string Kind,
    string Title,
    string Snippet,
    string Location,
    bool IsStashed,
    ManuscriptNodeType? NodeType = null,
    ResearchKind? ResearchKind = null,
    StoryElementType? ElementType = null);

/// <summary>
/// Quick search (catalog 15.10) and project search (1.14) over projects, manuscript, research and the Story Bible.
/// Only projects the user can view are searched; hits for content deleted since it was indexed are dropped.
/// </summary>
public sealed class SearchService(IAppDbContext db, ICurrentUser currentUser, IProjectAuthorizer authorizer, ISearchIndex index)
{
    public async Task<IReadOnlyList<SearchResult>> SearchAsync(
        string query, Guid? projectId = null, int maxResults = 30, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        Dictionary<Guid, string> projects;
        if (projectId is { } only)
        {
            await authorizer.EnsureAsync(only, ProjectPermission.View, cancellationToken);
            projects = await db.Projects.AsNoTracking().Where(p => p.Id == only).ToDictionaryAsync(p => p.Id, p => p.Title, cancellationToken);
        }
        else
        {
            var userId = currentUser.UserId;
            projects = await db.ProjectMembers.AsNoTracking()
                .Where(m => m.UserId == userId && (m.Role == ProjectRole.Owner || m.Project!.Visibility == ProjectVisibility.Shared))
                .Select(m => new { m.Project!.Id, m.Project.Title })
                .ToDictionaryAsync(p => p.Id, p => p.Title, cancellationToken);
        }

        var hits = index.Search(query, projects.Keys.ToList(), maxResults * 2);
        if (hits.Count == 0)
        {
            return [];
        }

        List<Guid> Ids(string kind) => hits.Where(h => h.Kind == kind).Select(h => h.Id).ToList();
        var nodeIds = Ids(SearchKinds.Manuscript);
        var researchIds = Ids(SearchKinds.Research);
        var elementIds = Ids(SearchKinds.StoryElement);

        var nodes = await db.ManuscriptNodes.AsNoTracking().Where(n => nodeIds.Contains(n.Id))
            .Select(n => new { n.Id, n.NodeType, n.ParentId, n.IsStashed }).ToDictionaryAsync(n => n.Id, cancellationToken);
        var parentIds = nodes.Values.Where(n => n.ParentId != null).Select(n => n.ParentId!.Value).Distinct().ToList();
        var parents = await db.ManuscriptNodes.AsNoTracking().Where(n => parentIds.Contains(n.Id))
            .Select(n => new { n.Id, n.Title, n.NodeType, n.IsStashed }).ToDictionaryAsync(n => n.Id, cancellationToken);
        var research = await db.ResearchItems.AsNoTracking().Where(r => researchIds.Contains(r.Id))
            .Select(r => new { r.Id, r.Kind, r.IsStashed }).ToDictionaryAsync(r => r.Id, cancellationToken);
        var elements = await db.StoryElements.AsNoTracking().Where(e => elementIds.Contains(e.Id))
            .Select(e => new { e.Id, e.Type, e.IsStashed }).ToDictionaryAsync(e => e.Id, cancellationToken);

        var results = new List<SearchResult>();
        foreach (var hit in hits)
        {
            var projectTitle = projects.GetValueOrDefault(hit.ProjectId, "");
            SearchResult? result = null;
            switch (hit.Kind)
            {
                case SearchKinds.Project:
                    result = new SearchResult(hit.Id, hit.ProjectId, projectTitle, hit.Kind, hit.Title, hit.Snippet, "Project", false);
                    break;
                case SearchKinds.Manuscript when nodes.GetValueOrDefault(hit.Id) is { } node:
                    var parent = node.ParentId is { } p ? parents.GetValueOrDefault(p) : null;
                    var location = parent is null ? "Manuscript"
                        : parent.NodeType switch
                        {
                            ManuscriptNodeType.FrontMatter => "Front matter",
                            ManuscriptNodeType.BackMatter => "Back matter",
                            ManuscriptNodeType.Body => "Manuscript",
                            _ => parent.Title,
                        };
                    var stashed = node.IsStashed || parent?.IsStashed == true;
                    result = new SearchResult(hit.Id, hit.ProjectId, projectTitle, hit.Kind, hit.Title, hit.Snippet,
                        stashed ? "Stash" : location, stashed, NodeType: node.NodeType);
                    break;
                case SearchKinds.Research when research.GetValueOrDefault(hit.Id) is { } item:
                    result = new SearchResult(hit.Id, hit.ProjectId, projectTitle, hit.Kind, hit.Title, hit.Snippet,
                        item.IsStashed ? "Stash" : "Research", item.IsStashed, ResearchKind: item.Kind);
                    break;
                case SearchKinds.StoryElement when elements.GetValueOrDefault(hit.Id) is { } element:
                    result = new SearchResult(hit.Id, hit.ProjectId, projectTitle, hit.Kind, hit.Title, hit.Snippet,
                        element.IsStashed ? "Stash" : element.Type.Plural(), element.IsStashed, ElementType: element.Type);
                    break;
            }

            if (result is not null)
            {
                results.Add(result);
                if (results.Count == maxResults)
                {
                    break;
                }
            }
        }

        return results;
    }
}
