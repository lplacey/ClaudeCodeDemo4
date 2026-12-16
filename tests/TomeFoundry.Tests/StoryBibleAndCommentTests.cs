using TomeFoundry.Application;
using TomeFoundry.Application.Comments;
using TomeFoundry.Application.Research;
using TomeFoundry.Application.StoryBible;
using TomeFoundry.Domain;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Projects;
using TomeFoundry.Domain.StoryBible;

namespace TomeFoundry.Tests;

/// <summary>The Story Bible (catalog 5.1, 5.2, 5.5, 6.1, 6.3–6.5) and universal comments (15.25, 2.18, 10.5), against LocalDB.</summary>
public sealed class StoryBibleAndCommentTests(LocalDbFixture database) : ServiceTestBase(database), IClassFixture<LocalDbFixture>
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Fact]
    public async Task CharactersAndLocationsHaveProfilesPicturesAndNotes()
    {
        var project = await NewProjectAsync();
        var hero = await Run<StoryBibleService, Guid>(s => s.CreateAsync(project, StoryElementType.Character, "Mara Quell"));
        var villain = await Run<StoryBibleService, Guid>(s => s.CreateAsync(project, StoryElementType.Character));
        var harbour = await Run<StoryBibleService, Guid>(s => s.CreateAsync(project, StoryElementType.Location, "Saltmarsh Harbour"));

        var details = await Run<StoryBibleService, StoryElementDetails>(s => s.GetAsync(villain));
        Assert.Equal("New character", details.Name);
        Assert.Equal(StoryElementType.Character.DefaultFields(), details.Fields.Select(f => f.Name));

        var input = StoryElementInput.From(await Run<StoryBibleService, StoryElementDetails>(s => s.GetAsync(hero)));
        input.Tagline = "  Protagonist ";
        input.Fields.First(f => f.Name == "Age").Value = "34";
        input.Fields.Add(new StoryField { Name = "Eye colour", Value = "Grey" });
        input.Fields.Add(new StoryField()); // blank rows are dropped
        await Run<StoryBibleService>(s => s.UpdateAsync(hero, input));
        await Run<StoryBibleService, DateTimeOffset>(s => s.SaveContentAsync(hero, Content("Grew up on the docks")));
        using (var image = new MemoryStream(Png))
        {
            await Run<StoryBibleService, Guid>(s => s.SetImageAsync(hero, image, "mara.png"));
        }

        details = await Run<StoryBibleService, StoryElementDetails>(s => s.GetAsync(hero));
        Assert.Equal("Protagonist", details.Tagline);
        Assert.Equal("34", details.Fields.Single(f => f.Name == "Age").Value);
        Assert.Equal(StoryElementType.Character.DefaultFields().Count + 1, details.Fields.Count);
        Assert.NotNull(details.ImageMediaId);

        var characters = await Run<StoryBibleService, IReadOnlyList<StoryElementSummary>>(s => s.ListAsync(project, StoryElementType.Character));
        Assert.Equal(["Mara Quell", "New character"], characters.Select(c => c.Name));
        Assert.Equal("Grew up on the docks", characters[0].Preview);

        await Run<StoryBibleService>(s => s.MoveAsync(villain, 0));
        Assert.Equal(["New character", "Mara Quell"],
            (await Run<StoryBibleService, IReadOnlyList<StoryElementSummary>>(s => s.ListAsync(project, StoryElementType.Character))).Select(c => c.Name));
        Assert.Equal(3, (await Run<StoryBibleService, IReadOnlyList<StoryElementSummary>>(s => s.ListAsync(project))).Count);

        await Run<StoryBibleService>(s => s.DeleteAsync(harbour));
        await Assert.ThrowsAsync<NotFoundException>(() => Run<StoryBibleService, StoryElementDetails>(s => s.GetAsync(harbour)));
    }

    [Fact]
    public async Task ProfilesAreValidatedAndProtected()
    {
        var project = await NewProjectAsync();
        var id = await Run<StoryBibleService, Guid>(s => s.CreateAsync(project, StoryElementType.Theme, "Grief"));
        await Assert.ThrowsAsync<AppValidationException>(() => Run<StoryBibleService>(s => s.UpdateAsync(id, new StoryElementInput { Name = " " })));
        await Assert.ThrowsAsync<AppValidationException>(() => Run<StoryBibleService>(s => s.UpdateAsync(id, new StoryElementInput
        {
            Name = "Grief",
            Fields = [new StoryField { Name = "Essay", Value = new string('x', StoryBibleService.MaxFieldValueLength + 1) }],
        })));

        var viewer = await AddMemberAsync(project, ProjectRole.Viewer);
        Assert.Equal("Grief", (await Run<StoryBibleService, StoryElementDetails>(s => s.GetAsync(id), viewer)).Name);
        await Assert.ThrowsAsync<ForbiddenException>(() => Run<StoryBibleService, Guid>(s => s.CreateAsync(project, StoryElementType.Character), viewer));
        await Assert.ThrowsAsync<NotFoundException>(() => Run<StoryBibleService, StoryElementDetails>(s => s.GetAsync(id), Guid.NewGuid()));
    }

    [Fact]
    public async Task CommentsAttachToManuscriptResearchAndStoryElements()
    {
        var project = await NewProjectAsync();
        var scene = (await TreeAsync(project)).Nodes.First(n => n.NodeType == ManuscriptNodeType.Scene).Id;
        var note = await Run<ResearchService, Guid>(s => s.CreateNoteAsync(project, "Tide tables"));
        var hero = await Run<StoryBibleService, Guid>(s => s.CreateAsync(project, StoryElementType.Character, "Mara"));

        var onPassage = await Run<CommentService, Guid>(s => s.AddAsync(project, ContentTarget.Manuscript, scene, " Too slow here ", "The harbour lay\nquiet"));
        await Run<CommentService, Guid>(s => s.AddAsync(project, ContentTarget.Research, note, "Check the 1890 tables"));
        await Run<CommentService, Guid>(s => s.AddAsync(project, ContentTarget.StoryElement, hero, "Needs a flaw"));

        var all = await Run<CommentService, IReadOnlyList<CommentSummary>>(s => s.ListAsync(project));
        Assert.Equal(["Scene 1", "Tide tables", "Mara"], all.Select(c => c.TargetTitle));
        Assert.Equal(("Too slow here", "The harbour lay quiet", true, true), (all[0].Body, all[0].Quote, all[0].IsMine, all[0].CanDelete));

        Assert.Equal([onPassage], await Run<CommentService, IReadOnlyList<Guid>>(s => s.OpenIdsAsync(ContentTarget.Manuscript, scene)));
        await Run<CommentService>(s => s.SetResolvedAsync(onPassage, true));
        Assert.Empty(await Run<CommentService, IReadOnlyList<Guid>>(s => s.OpenIdsAsync(ContentTarget.Manuscript, scene)));
        Assert.Equal(2, (await Run<CommentService, IReadOnlyList<CommentSummary>>(s => s.ListAsync(project, includeResolved: false))).Count);

        // Comments on deleted items drop out of the list.
        await Run<ResearchService>(s => s.DeleteAsync(note));
        Assert.Equal(["Scene 1", "Mara"], (await Run<CommentService, IReadOnlyList<CommentSummary>>(s => s.ListAsync(project))).Select(c => c.TargetTitle));

        await Assert.ThrowsAsync<AppValidationException>(() => Run<CommentService, Guid>(s => s.AddAsync(project, ContentTarget.StoryElement, hero, "  ")));
        await Assert.ThrowsAsync<NotFoundException>(() => Run<CommentService, Guid>(s => s.AddAsync(project, ContentTarget.Manuscript, Guid.NewGuid(), "x")));
    }

    [Fact]
    public async Task AnnotatorsCommentButOnlyAuthorsEditAndEditorsModerate()
    {
        var project = await NewProjectAsync();
        var scene = (await TreeAsync(project)).Nodes.First(n => n.NodeType == ManuscriptNodeType.Scene).Id;
        var annotator = await AddMemberAsync(project, ProjectRole.Annotator);
        var viewer = await AddMemberAsync(project, ProjectRole.Viewer);

        var theirs = await Run<CommentService, Guid>(s => s.AddAsync(project, ContentTarget.Manuscript, scene, "Lovely line"), annotator);
        var mine = await Run<CommentService, Guid>(s => s.AddAsync(project, ContentTarget.Manuscript, scene, "Thanks"));
        await Assert.ThrowsAsync<ForbiddenException>(() => Run<CommentService, Guid>(s => s.AddAsync(project, ContentTarget.Manuscript, scene, "Hi"), viewer));

        var seenByAnnotator = await Run<CommentService, IReadOnlyList<CommentSummary>>(s => s.ListAsync(project), annotator);
        Assert.Equal([(true, true), (false, false)], seenByAnnotator.Select(c => (c.IsMine, c.CanDelete)));

        await Assert.ThrowsAsync<ForbiddenException>(() => Run<CommentService>(s => s.EditAsync(theirs, "Changed")));
        await Assert.ThrowsAsync<ForbiddenException>(() => Run<CommentService>(s => s.DeleteAsync(mine), annotator));
        await Run<CommentService>(s => s.SetResolvedAsync(mine, true), annotator);
        await Run<CommentService>(s => s.EditAsync(theirs, "Lovely line!"), annotator);
        await Run<CommentService>(s => s.DeleteAsync(theirs)); // the owner can edit, so can delete anyone's

        var left = Assert.Single(await Run<CommentService, IReadOnlyList<CommentSummary>>(s => s.ListAsync(project)));
        Assert.True(left.IsResolved);
    }
}
