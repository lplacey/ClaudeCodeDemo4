using Microsoft.Extensions.Options;
using TomeFoundry.Application;
using TomeFoundry.Application.Search;
using TomeFoundry.Infrastructure.Search;

namespace TomeFoundry.Tests;

public sealed class LuceneSearchIndexTests : IDisposable
{
    private readonly TempFolder temp = new();
    private readonly LuceneSearchIndex index;

    public LuceneSearchIndexTests() =>
        index = new LuceneSearchIndex(Options.Create(new StorageOptions { IndexRoot = temp.Path }));

    public void Dispose()
    {
        index.Dispose();
        temp.Dispose();
    }

    [Fact]
    public void FindsByTitleAndBodyPrefixes()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        index.Upsert(new SearchDocument(a, a, "project", "The Lighthouse Keeper", "A gothic mystery on the Cornish coast"));
        index.Upsert(new SearchDocument(b, b, "project", "Starfall", "Space opera"));

        Assert.Equal(a, Assert.Single(index.Search("lightho")).Id);
        Assert.Equal(a, Assert.Single(index.Search("GOTHIC cornish")).Id);
        Assert.Equal(b, Assert.Single(index.Search("space")).Id);
        Assert.Empty(index.Search("gothic space"));
        Assert.Empty(index.Search("   "));
    }

    [Fact]
    public void UpsertReplacesAndDeleteRemoves()
    {
        var id = Guid.NewGuid();
        index.Upsert(new SearchDocument(id, id, "project", "Draft title", ""));
        index.Upsert(new SearchDocument(id, id, "project", "Final title", ""));

        Assert.Empty(index.Search("draft"));
        Assert.Equal("Final title", Assert.Single(index.Search("final")).Title);

        index.Delete(id);
        Assert.Empty(index.Search("final"));
        Assert.True(index.IsEmpty);
    }

    [Fact]
    public void RestrictsResultsToGivenProjects()
    {
        var mine = Guid.NewGuid();
        var theirs = Guid.NewGuid();
        index.Upsert(new SearchDocument(mine, mine, "project", "Dragon tale", ""));
        index.Upsert(new SearchDocument(theirs, theirs, "project", "Dragon saga", ""));

        Assert.Equal(mine, Assert.Single(index.Search("dragon", [mine])).ProjectId);
        Assert.Empty(index.Search("dragon", []));
        Assert.Equal(2, index.Search("dragon").Count);
    }

    [Fact]
    public void SurvivesReopening()
    {
        var id = Guid.NewGuid();
        index.Upsert(new SearchDocument(id, id, "project", "Persistent", ""));
        index.Dispose();

        using var reopened = new LuceneSearchIndex(Options.Create(new StorageOptions { IndexRoot = temp.Path }));
        Assert.Single(reopened.Search("persist"));
    }
}
