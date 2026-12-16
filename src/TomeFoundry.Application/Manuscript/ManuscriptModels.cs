using System.ComponentModel.DataAnnotations;
using TomeFoundry.Domain.Manuscript;

namespace TomeFoundry.Application.Manuscript;

/// <summary>A node as shown in the tree. Nodes are returned depth-first, with their depth, in display order.</summary>
public sealed record NodeSummary(
    Guid Id,
    Guid? ParentId,
    ManuscriptNodeType NodeType,
    string Title,
    int SortOrder,
    int Depth,
    NodeStatus Status,
    bool HasSummary,
    bool IsFavorite,
    int WordCount);

public sealed class ManuscriptTree(IReadOnlyList<NodeSummary> nodes)
{
    public IReadOnlyList<NodeSummary> Nodes { get; } = nodes;

    public NodeSummary? Find(Guid id) => Nodes.FirstOrDefault(n => n.Id == id);

    public NodeSummary Section(ManuscriptNodeType section) => Nodes.First(n => n.NodeType == section);

    public IEnumerable<NodeSummary> ChildrenOf(Guid id) => Nodes.Where(n => n.ParentId == id).OrderBy(n => n.SortOrder);

    /// <summary>The node and everything beneath it, in display order.</summary>
    public IEnumerable<NodeSummary> Subtree(Guid id)
    {
        var start = Nodes.ToList().FindIndex(n => n.Id == id);
        if (start < 0)
        {
            yield break;
        }

        var depth = Nodes[start].Depth;
        yield return Nodes[start];
        for (var i = start + 1; i < Nodes.Count && Nodes[i].Depth > depth; i++)
        {
            yield return Nodes[i];
        }
    }

    /// <summary>Word count of a node including everything beneath it.</summary>
    public int TotalWords(Guid id) => Subtree(id).Sum(n => n.WordCount);

    /// <summary>The nearest enclosing chapter (or the node itself when it is a chapter).</summary>
    public NodeSummary? ChapterOf(Guid id)
    {
        for (var node = Find(id); node is not null; node = node.ParentId is { } p ? Find(p) : null)
        {
            if (node.NodeType == ManuscriptNodeType.Chapter)
            {
                return node;
            }
        }

        return null;
    }

    /// <summary>The first document worth opening: the first scene, else the first chapter, else the first page.</summary>
    public NodeSummary? FirstDocument() =>
        Nodes.FirstOrDefault(n => n.NodeType == ManuscriptNodeType.Scene)
        ?? Nodes.FirstOrDefault(n => n.NodeType == ManuscriptNodeType.Chapter)
        ?? Nodes.FirstOrDefault(n => !n.NodeType.IsContainer());
}

public sealed record NodeDetails(
    Guid Id,
    Guid ProjectId,
    Guid? ParentId,
    ManuscriptNodeType NodeType,
    string Title,
    NodeStatus Status,
    string? Summary,
    bool IsFavorite,
    int WordCount,
    int CharacterCount,
    DateTimeOffset UpdatedUtc);

public sealed class NodeDetailsInput
{
    [Required(ErrorMessage = "A title is required.")]
    [MaxLength(200)]
    public string Title { get; set; } = "";

    public NodeStatus Status { get; set; }

    [MaxLength(4000)]
    public string? Summary { get; set; }

    public static NodeDetailsInput From(NodeDetails details) =>
        new() { Title = details.Title, Status = details.Status, Summary = details.Summary };
}

/// <summary>Editor content for one node, as stored.</summary>
public sealed record NodeContent(Guid NodeId, string Title, ManuscriptNodeType NodeType, int Depth, string ContentJson);

/// <summary>A save request from the editor.</summary>
public sealed record ContentUpdate(string ContentJson, string PlainText);

public sealed record SaveResult(int WordCount, int CharacterCount, DateTimeOffset SavedUtc);

/// <summary>A manuscript item in the Stash, with words including everything beneath it.</summary>
public sealed record StashedNode(Guid Id, ManuscriptNodeType NodeType, string Title, int Words, string Preview, DateTimeOffset StashedUtc);
