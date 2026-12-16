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
/// <para>
/// Changes are visible to the next search straight away (a near-real-time reader over the writer) but are written to
/// disk shortly afterwards in the background, so autosaves don't wait for a disk flush. If the app stops before
/// then, the index is a few changes behind; the database stays complete, and the index can be rebuilt from it.
/// </para>
/// </summary>
public sealed class LuceneSearchIndex : ISearchIndex, IDisposable
{
    private const LuceneVersion Version = LuceneVersion.LUCENE_48;
    private const int MaxFilterClauses = 1000;
    private const string ContentVersionKey = "tfContentVersion";
    private const int SnippetRadius = 90;
    private static readonly TimeSpan CommitDelay = TimeSpan.FromSeconds(1);

    private readonly LuceneDirectory directory;
    private readonly StandardAnalyzer analyzer;
    private readonly IndexWriter writer;
    private readonly SearcherManager searcherManager;
    private readonly object commitGate = new();
    private readonly Timer commitTimer;
    private volatile bool stale;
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
        ContentVersion = writer.CommitData.TryGetValue(ContentVersionKey, out var stored) && int.TryParse(stored, out var v) ? v : 0;
        writer.Commit();
        searcherManager = new SearcherManager(writer, applyAllDeletes: true, searcherFactory: null);
        commitTimer = new Timer(_ => Commit(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool IsEmpty => writer.NumDocs == 0;

    /// <summary>The <see cref="SearchKinds.ContentVersion"/> the index was last rebuilt for (0 for indexes older than Phase 1.5).</summary>
    public int ContentVersion { get; private set; }

    public void Upsert(SearchDocument document)
    {
        writer.UpdateDocument(new Term("id", document.Id.ToString("N")), ToLucene(document));
        Changed();
    }

    public void UpsertMany(IEnumerable<SearchDocument> documents)
    {
        foreach (var document in documents)
        {
            writer.UpdateDocument(new Term("id", document.Id.ToString("N")), ToLucene(document));
        }

        Changed();
    }

    public void Delete(Guid id)
    {
        writer.DeleteDocuments(new Term("id", id.ToString("N")));
        Changed();
    }

    public void DeleteProject(Guid projectId)
    {
        writer.DeleteDocuments(new Term("projectId", projectId.ToString("N")));
        Changed();
    }

    /// <summary>Empties the index and records the content version it is about to be rebuilt for.</summary>
    public void Reset(int contentVersion)
    {
        writer.DeleteAll();
        ContentVersion = contentVersion;
        Changed();
    }

    public IReadOnlyList<SearchHit> Search(string query, IReadOnlyCollection<Guid>? projectIds = null, int maxResults = 50, string? kind = null)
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

        if (kind is not null)
        {
            boolean.Add(new TermQuery(new Term("kind", kind)), Occur.MUST);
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
        if (stale)
        {
            // Reopens over the writer's uncommitted changes (near-real-time), which is much cheaper than a commit.
            stale = false;
            searcherManager.MaybeRefreshBlocking();
        }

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
                    scoreDoc.Score,
                    Snippet(doc.Get("body") ?? "", words));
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

        commitTimer.Dispose();
        Commit();
        lock (commitGate)
        {
            disposed = true;
        }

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

    /// <summary>The text around the first word that starts with one of the query words, cut at word boundaries.</summary>
    internal static string Snippet(string body, IReadOnlyList<string> words)
    {
        if (body.Length == 0)
        {
            return "";
        }

        var at = -1;
        for (var i = 0; i < body.Length && at < 0; i++)
        {
            if (!char.IsLetterOrDigit(body[i]) || (i > 0 && char.IsLetterOrDigit(body[i - 1])))
            {
                continue;
            }

            foreach (var word in words)
            {
                if (string.Compare(body, i, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    at = i;
                    break;
                }
            }
        }

        if (at < 0)
        {
            return "";
        }

        var start = Math.Max(0, at - SnippetRadius);
        var end = Math.Min(body.Length, at + SnippetRadius * 2);
        while (start > 0 && !char.IsWhiteSpace(body[start - 1]) && at - start < SnippetRadius + 20)
        {
            start--;
        }

        while (end < body.Length && !char.IsWhiteSpace(body[end]) && end - at < SnippetRadius * 2 + 20)
        {
            end++;
        }

        var text = body[start..end].ReplaceLineEndings(" ").Trim();
        return (start > 0 ? "…" : "") + text + (end < body.Length ? "…" : "");
    }

    private static Document ToLucene(SearchDocument document) =>
    [
        new StringField("id", document.Id.ToString("N"), Field.Store.YES),
        new StringField("projectId", document.ProjectId.ToString("N"), Field.Store.YES),
        new StringField("kind", document.Kind, Field.Store.YES),
        new TextField("title", document.Title, Field.Store.YES),
        // Stored so results can show a snippet; chapters are text, so this stays small next to the media files.
        new TextField("body", document.Body, Field.Store.YES),
    ];

    /// <summary>Marks searches as needing a fresh reader and schedules the disk commit (pushed back by each further change).</summary>
    private void Changed()
    {
        stale = true;
        lock (commitGate)
        {
            if (!disposed)
            {
                commitTimer.Change(CommitDelay, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void Commit()
    {
        lock (commitGate)
        {
            if (disposed)
            {
                return;
            }

            writer.SetCommitData(new Dictionary<string, string> { [ContentVersionKey] = ContentVersion.ToString() });
            writer.Commit();
        }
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
