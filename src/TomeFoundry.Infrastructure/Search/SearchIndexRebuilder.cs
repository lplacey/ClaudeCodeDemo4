using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Search;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Infrastructure.Persistence;

namespace TomeFoundry.Infrastructure.Search;

/// <summary>Rebuilds the whole search index from the database: at first start, after an upgrade that indexes new content, and after a restore.</summary>
internal static class SearchIndexRebuilder
{
    private const int BatchSize = 200;

    /// <summary>Returns the number of documents indexed.</summary>
    public static async Task<int> RebuildAsync(TomeFoundryDbContext db, LuceneSearchIndex index, CancellationToken cancellationToken = default)
    {
        index.Reset(SearchKinds.ContentVersion);
        var count = 0;

        void Flush(List<SearchDocument> batch)
        {
            index.UpsertMany(batch);
            count += batch.Count;
            batch.Clear();
        }

        var documents = new List<SearchDocument>();
        foreach (var project in await db.Projects.AsNoTracking().ToListAsync(cancellationToken))
        {
            documents.Add(SearchDocuments.ForProject(project));
        }

        Flush(documents);

        // Content of deleted projects stays out: the Projects query filter hides them.
        var live = db.Projects.Select(p => p.Id);
        // Loaded first: the text is fetched per batch, and the connection can't run a second query while a reader is open.
        var nodes = await db.ManuscriptNodes.AsNoTracking()
            .Where(n => live.Contains(n.ProjectId) && n.NodeType != ManuscriptNodeType.FrontMatter
                && n.NodeType != ManuscriptNodeType.Body && n.NodeType != ManuscriptNodeType.BackMatter)
            .ToListAsync(cancellationToken);
        foreach (var node in nodes)
        {
            documents.Add(SearchDocuments.ForNode(node, null));
            if (documents.Count == BatchSize)
            {
                await AddTextAsync(db, documents, cancellationToken);
                Flush(documents);
            }
        }

        await AddTextAsync(db, documents, cancellationToken);
        Flush(documents);

        await foreach (var item in db.ResearchItems.AsNoTracking().Where(r => live.Contains(r.ProjectId)).AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            documents.Add(SearchDocuments.ForResearch(item));
            if (documents.Count == BatchSize)
            {
                Flush(documents);
            }
        }

        await foreach (var element in db.StoryElements.AsNoTracking().Where(e => live.Contains(e.ProjectId)).AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            documents.Add(SearchDocuments.ForStoryElement(element));
            if (documents.Count == BatchSize)
            {
                Flush(documents);
            }
        }

        Flush(documents);
        return count;
    }

    /// <summary>Replaces each manuscript document in the batch with one that includes the node's text.</summary>
    private static async Task AddTextAsync(TomeFoundryDbContext db, List<SearchDocument> batch, CancellationToken cancellationToken)
    {
        var ids = batch.Select(d => d.Id).ToList();
        var texts = await db.ManuscriptContents.AsNoTracking().Where(c => ids.Contains(c.NodeId))
            .ToDictionaryAsync(c => c.NodeId, c => c.PlainText, cancellationToken);
        for (var i = 0; i < batch.Count; i++)
        {
            if (texts.TryGetValue(batch[i].Id, out var text) && text.Length > 0)
            {
                batch[i] = batch[i] with { Body = string.IsNullOrEmpty(batch[i].Body) ? text : batch[i].Body + "\n" + text };
            }
        }
    }
}
