using Lucene.Net.Analysis.Standard;
using Lucene.Net.Documents;
using Lucene.Net.Index;
using Lucene.Net.Search;
using Lucene.Net.Store;
using Lucene.Net.Util;
using Microsoft.Extensions.Options;
using TomeFoundry.Application;
using TomeFoundry.Application.Search;
using LuceneDirectory = Lucene.Net.Store.Directory;

namespace TomeFoundry.Infrastructure.Search;

/// <summary>
/// Lucene.NET index on local disk. One writer per process (Lucene holds a lock file),
/// so this is registered as a singleton. Matches every word of the query as a prefix in title or body.
/// </summary>
public sealed class LuceneSearchIndex : ISearchIndex, IDisposable
{
    private const LuceneVersion Version = LuceneVersion.LUCENE_48;
    private const int MaxFilterClauses = 1000;

    private readonly LuceneDirectory directory;
    private readonly StandardAnalyzer analyzer;
    private readonly IndexWriter writer;
    private readonly SearcherManager searcherManager;
    private bool disposed;

    public LuceneSearchIndex(IOptions<StorageOptions> options)
    {
        if (string.IsNullOrWhiteSpace(options.Value.IndexRoot))
        {
            throw new InvalidOperationException("Storage:IndexRoot is not configured.");
        }

        var path = System.IO.Directory.CreateDirectory(Path.GetFullPath(options.Value.IndexRoot));
        directory = FSDirectory.Open(path);
        analyzer = new StandardAnalyzer(Version);
        writer = new IndexWriter(directory, new IndexWriterConfig(Version, analyzer) { OpenMode = OpenMode.CREATE_OR_APPEND });
        writer.Commit();
        searcherManager = new SearcherManager(writer, applyAllDeletes: true, searcherFactory: null);
    }

    public bool IsEmpty => writer.NumDocs == 0;

    public void Upsert(SearchDocument document)
    {
        var doc = new Document
        {
            new StringField("id", document.Id.ToString("N"), Field.Store.YES),
            new StringField("projectId", document.ProjectId.ToString("N"), Field.Store.YES),
            new StringField("kind", document.Kind, Field.Store.YES),
            new TextField("title", document.Title, Field.Store.YES),
            new TextField("body", document.Body, Field.Store.NO),
        };
        writer.UpdateDocument(new Term("id", document.Id.ToString("N")), doc);
        CommitAndRefresh();
    }

    public void Delete(Guid id)
    {
        writer.DeleteDocuments(new Term("id", id.ToString("N")));
        CommitAndRefresh();
    }

    public IReadOnlyList<SearchHit> Search(string query, IReadOnlyCollection<Guid>? projectIds = null, int maxResults = 50)
    {
        var words = Tokenize(query);
        if (words.Count == 0 || projectIds is { Count: 0 })
        {
            return [];
        }

        var boolean = new BooleanQuery();
        foreach (var word in words)
        {
            var anyField = new BooleanQuery
            {
                { new PrefixQuery(new Term("title", word)) { Boost = 2f }, Occur.SHOULD },
                { new PrefixQuery(new Term("body", word)), Occur.SHOULD },
            };
            boolean.Add(anyField, Occur.MUST);
        }

        var filterInQuery = projectIds is not null && projectIds.Count <= MaxFilterClauses;
        if (filterInQuery)
        {
            var projects = new BooleanQuery();
            foreach (var id in projectIds!)
            {
                projects.Add(new TermQuery(new Term("projectId", id.ToString("N"))), Occur.SHOULD);
            }

            boolean.Add(projects, Occur.MUST);
        }

        var allowed = projectIds is not null && !filterInQuery ? projectIds.ToHashSet() : null;
        var searcher = searcherManager.Acquire();
        try
        {
            var top = searcher.Search(boolean, allowed is null ? maxResults : maxResults * 4);
            var hits = new List<SearchHit>();
            foreach (var scoreDoc in top.ScoreDocs)
            {
                var doc = searcher.Doc(scoreDoc.Doc);
                var hit = new SearchHit(
                    Guid.ParseExact(doc.Get("id"), "N"),
                    Guid.ParseExact(doc.Get("projectId"), "N"),
                    doc.Get("kind"),
                    doc.Get("title"),
                    scoreDoc.Score);
                if (allowed is null || allowed.Contains(hit.ProjectId))
                {
                    hits.Add(hit);
                }

                if (hits.Count == maxResults)
                {
                    break;
                }
            }

            return hits;
        }
        finally
        {
            searcherManager.Release(searcher);
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        searcherManager.Dispose();
        writer.Dispose();
        analyzer.Dispose();
        directory.Dispose();
    }

    /// <summary>Lower-cased words, split on anything that isn't a letter or digit (matches StandardAnalyzer output for normal text).</summary>
    internal static List<string> Tokenize(string query) =>
        query.SplitWhere(c => !char.IsLetterOrDigit(c))
            .Where(w => w.Length > 0)
            .Select(w => w.ToLowerInvariant())
            .Distinct()
            .Take(10)
            .ToList();

    private void CommitAndRefresh()
    {
        writer.Commit();
        searcherManager.MaybeRefreshBlocking();
    }
}

file static class StringSplitExtensions
{
    public static string[] SplitWhere(this string value, Func<char, bool> isSeparator)
    {
        var parts = new List<string>();
        var start = 0;
        for (var i = 0; i <= value.Length; i++)
        {
            if (i == value.Length || isSeparator(value[i]))
            {
                if (i > start)
                {
                    parts.Add(value[start..i]);
                }

                start = i + 1;
            }
        }

        return [.. parts];
    }
}
