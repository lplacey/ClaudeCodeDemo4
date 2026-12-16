using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TomeFoundry.Application.Formats;

/// <summary>
/// A node of the editor's ProseMirror document (TipTap StarterKit schema): doc, paragraph, heading, blockquote,
/// bulletList, orderedList, listItem, horizontalRule, hardBreak and text. Importers build these and exporters read them,
/// so every format converts to and from the same model the editor stores.
/// </summary>
public sealed class PmNode
{
    public string Type { get; init; } = "";

    public Dictionary<string, object?>? Attrs { get; set; }

    public List<PmNode>? Content { get; set; }

    /// <summary>Only for text nodes.</summary>
    public string? Text { get; init; }

    public List<PmMark>? Marks { get; set; }

    public IReadOnlyList<PmNode> Children => Content ?? (IReadOnlyList<PmNode>)[];

    public bool IsText => Type == "text";

    public bool IsTextBlock => Type is "paragraph" or "heading";

    public string? Attr(string name) => Attrs?.GetValueOrDefault(name) switch
    {
        null => null,
        string s => s,
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        var other => other.ToString(),
    };

    public int IntAttr(string name, int fallback) =>
        int.TryParse(Attr(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    public bool HasMark(string type) => Marks?.Any(m => m.Type == type) == true;

    /// <summary>The text of this node and everything inside it (hard breaks become newlines).</summary>
    public string InnerText()
    {
        if (IsText)
        {
            return Text ?? "";
        }

        if (Type == "hardBreak")
        {
            return "\n";
        }

        var text = new StringBuilder();
        foreach (var child in Children)
        {
            text.Append(child.InnerText());
        }

        return text.ToString();
    }

    public JsonObject ToJson()
    {
        var json = new JsonObject { ["type"] = Type };
        if (Attrs is { Count: > 0 })
        {
            var attrs = new JsonObject();
            foreach (var (key, value) in Attrs)
            {
                attrs[key] = value switch
                {
                    null => null,
                    string s => JsonValue.Create(s),
                    int i => JsonValue.Create(i),
                    bool b => JsonValue.Create(b),
                    double d => JsonValue.Create(d),
                    _ => JsonValue.Create(value.ToString()),
                };
            }

            json["attrs"] = attrs;
        }

        if (Text is not null)
        {
            json["text"] = Text;
        }

        if (Marks is { Count: > 0 })
        {
            json["marks"] = new JsonArray(Marks.Select(m => (JsonNode)m.ToJson()).ToArray());
        }

        if (Content is { Count: > 0 })
        {
            json["content"] = new JsonArray(Content.Select(c => (JsonNode)c.ToJson()).ToArray());
        }

        return json;
    }

    public static PmNode FromJson(JsonObject json)
    {
        var node = new PmNode
        {
            Type = json["type"]?.GetValue<string>() ?? "",
            Text = json["text"]?.GetValue<string>(),
        };
        if (json["attrs"] is JsonObject attrs)
        {
            node.Attrs = attrs.ToDictionary(a => a.Key, a => ToValue(a.Value));
        }

        if (json["marks"] is JsonArray marks)
        {
            node.Marks = marks.OfType<JsonObject>().Select(PmMark.FromJson).ToList();
        }

        if (json["content"] is JsonArray content)
        {
            node.Content = content.OfType<JsonObject>().Select(FromJson).ToList();
        }

        return node;
    }

    internal static object? ToValue(JsonNode? value) => value switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<int>(out var i) => i,
        JsonValue v when v.TryGetValue<double>(out var d) => d,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        _ => value.ToJsonString(),
    };
}

public sealed record PmMark(string Type, Dictionary<string, object?>? Attrs = null)
{
    public JsonObject ToJson()
    {
        var json = new JsonObject { ["type"] = Type };
        if (Attrs is { Count: > 0 })
        {
            json["attrs"] = new JsonObject(Attrs.Select(a => KeyValuePair.Create(a.Key, a.Value is null ? null : (JsonNode?)JsonValue.Create(a.Value.ToString()))));
        }

        return json;
    }

    public static PmMark FromJson(JsonObject json) =>
        new(json["type"]?.GetValue<string>() ?? "",
            json["attrs"] is JsonObject attrs ? attrs.ToDictionary(a => a.Key, a => PmNode.ToValue(a.Value)) : null);
}

/// <summary>Builds and reads editor documents.</summary>
public static class Pm
{
    public const string Bold = "bold";
    public const string Italic = "italic";
    public const string Underline = "underline";
    public const string Strike = "strike";
    public const string Highlight = "highlight";

    public static PmNode Doc(IEnumerable<PmNode> blocks) => new() { Type = "doc", Content = blocks.ToList() };

    public static PmNode Paragraph(IEnumerable<PmNode> inlines, string? align = null) =>
        new() { Type = "paragraph", Content = NonEmpty(inlines), Attrs = AlignAttrs(align) };

    public static PmNode Paragraph(string text) => Paragraph([Text(text)]);

    public static PmNode Heading(int level, IEnumerable<PmNode> inlines, string? align = null)
    {
        var attrs = AlignAttrs(align) ?? [];
        attrs["level"] = Math.Clamp(level, 1, 6);
        return new PmNode { Type = "heading", Content = NonEmpty(inlines), Attrs = attrs };
    }

    public static PmNode Heading(int level, string text) => Heading(level, [Text(text)]);

    public static PmNode Blockquote(IEnumerable<PmNode> blocks) => new() { Type = "blockquote", Content = EnsureBlocks(blocks) };

    public static PmNode BulletList(IEnumerable<PmNode> items) => new() { Type = "bulletList", Content = items.ToList() };

    public static PmNode OrderedList(IEnumerable<PmNode> items, int start = 1) =>
        new() { Type = "orderedList", Content = items.ToList(), Attrs = start == 1 ? null : new() { ["start"] = start } };

    public static PmNode ListItem(IEnumerable<PmNode> blocks) => new() { Type = "listItem", Content = EnsureBlocks(blocks) };

    public static PmNode HorizontalRule() => new() { Type = "horizontalRule" };

    public static PmNode HardBreak() => new() { Type = "hardBreak" };

    public static PmNode Text(string text, IEnumerable<string>? marks = null)
    {
        var list = marks?.Distinct().Select(m => new PmMark(m)).ToList();
        return new PmNode { Type = "text", Text = text, Marks = list is { Count: > 0 } ? list : null };
    }

    /// <summary>Serializes blocks as a stored editor document.</summary>
    public static string ToJson(IEnumerable<PmNode> blocks) => Doc(blocks).ToJson().ToJsonString();

    /// <summary>The top-level blocks of a stored editor document; empty for empty or unreadable content.</summary>
    public static List<PmNode> Blocks(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonNode.Parse(json) is JsonObject doc ? PmNode.FromJson(doc).Children.ToList() : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Plain text the way the editor produces it (getText with a newline between blocks), used for word counts and search.
    /// </summary>
    public static string PlainText(IEnumerable<PmNode> blocks)
    {
        var lines = new List<string>();
        void Visit(PmNode node)
        {
            if (node.IsTextBlock)
            {
                lines.Add(node.InnerText());
            }
            else
            {
                foreach (var child in node.Children)
                {
                    Visit(child);
                }
            }
        }

        foreach (var block in blocks)
        {
            Visit(block);
        }

        return string.Join('\n', lines);
    }

    /// <summary>True when the blocks hold no visible text.</summary>
    public static bool IsEmpty(IEnumerable<PmNode> blocks) => string.IsNullOrWhiteSpace(PlainText(blocks));

    private static Dictionary<string, object?>? AlignAttrs(string? align) =>
        align is "center" or "right" or "justify" ? new() { ["textAlign"] = align } : null;

    private static List<PmNode>? NonEmpty(IEnumerable<PmNode> inlines)
    {
        // ProseMirror rejects empty text nodes.
        var list = inlines.Where(n => !n.IsText || !string.IsNullOrEmpty(n.Text)).ToList();
        return list.Count > 0 ? list : null;
    }

    private static List<PmNode> EnsureBlocks(IEnumerable<PmNode> blocks)
    {
        var list = blocks.ToList();
        return list.Count > 0 ? list : [Paragraph([])];
    }
}

/// <summary>
/// Collects inline text with marks for one paragraph, merging neighbouring runs that share the same marks.
/// Used by every importer.
/// </summary>
public sealed class PmInlineBuilder
{
    private readonly List<PmNode> nodes = [];
    private readonly StringBuilder pending = new();
    private string[] pendingMarks = [];

    public bool IsEmpty => nodes.Count == 0 && pending.Length == 0;

    public void Add(string text, IEnumerable<string> marks)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var ordered = marks.Distinct().Order(StringComparer.Ordinal).ToArray();
        if (pending.Length > 0 && !ordered.SequenceEqual(pendingMarks))
        {
            FlushText();
        }

        pendingMarks = ordered;
        pending.Append(text);
    }

    public void AddBreak()
    {
        FlushText();
        nodes.Add(Pm.HardBreak());
    }

    /// <summary>Returns the inlines collected so far and starts again; leading and trailing whitespace is trimmed.</summary>
    public List<PmNode> Take()
    {
        FlushText();
        var result = new List<PmNode>(nodes);
        nodes.Clear();
        while (result.Count > 0 && result[^1].Type == "hardBreak")
        {
            result.RemoveAt(result.Count - 1);
        }

        if (result.Count > 0 && result[0].IsText)
        {
            result[0] = Retext(result[0], result[0].Text!.TrimStart());
        }

        if (result.Count > 0 && result[^1].IsText)
        {
            result[^1] = Retext(result[^1], result[^1].Text!.TrimEnd());
        }

        return result.Where(n => !n.IsText || n.Text!.Length > 0).ToList();
    }

    private void FlushText()
    {
        if (pending.Length > 0)
        {
            nodes.Add(Pm.Text(pending.ToString(), pendingMarks));
            pending.Clear();
        }
    }

    private static PmNode Retext(PmNode node, string text) => new() { Type = "text", Text = text, Marks = node.Marks };
}
