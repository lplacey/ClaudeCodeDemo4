using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using TomeFoundry.Application;
using TomeFoundry.Application.Formats;
using TomeFoundry.Application.Import;
using TomeFoundry.Domain.Manuscript;
using TomeFoundry.Domain.Research;

namespace TomeFoundry.Infrastructure.Formats;

/// <summary>
/// Scrivener import (catalog 16.19) from a zipped .scriv project (Scrivener 3 on Windows or Mac, and Scrivener 2).
/// The binder's Draft becomes the manuscript: folders that hold folders become parts, other folders and top-level
/// documents become chapters, and documents inside them become scenes. Synopses become summaries, document notes
/// become linked notes, and the Research folder (and other top-level folders) becomes the research library.
/// </summary>
public sealed class ScrivenerImporter : IManuscriptImporter
{
    /// <summary>Research files above this size are skipped rather than loaded into memory.</summary>
    private const long MaxResearchFileBytes = 100 * 1024 * 1024;

    public string Name => "Scrivener project (zipped .scriv folder)";

    public IReadOnlyList<string> Extensions { get; } = [".zip", ".scriv.zip"];

    public Task<ImportedManuscript> ReadAsync(Stream content, string fileName, ImportOptions options, CancellationToken cancellationToken = default)
    {
        using var zip = new ZipArchive(content, ZipArchiveMode.Read);
        var project = zip.Entries
            .Where(e => PathOf(e).EndsWith(".scrivx", StringComparison.OrdinalIgnoreCase) && !PathOf(e).StartsWith("__MACOSX", StringComparison.Ordinal))
            .OrderBy(e => PathOf(e).Count(c => c == '/'))
            .FirstOrDefault()
            ?? throw new AppValidationException("The zip file doesn't contain a Scrivener project (.scrivx file). Zip the whole .scriv folder and try again.");

        XDocument xml;
        using (var stream = project.Open())
        using (var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null }))
        {
            xml = XDocument.Load(reader);
        }

        var binder = xml.Root?.Element("Binder") ?? throw new InvalidDataException("The Scrivener project has no binder.");
        var projectPath = PathOf(project);
        var root = projectPath[..(projectPath.LastIndexOf('/') + 1)];
        var files = new ProjectFiles(zip, root);
        var title = Path.GetFileNameWithoutExtension(project.Name);
        var imported = new ImportedManuscript { Title = title.Length > 0 ? title : null };

        var skipped = 0;
        foreach (var item in binder.Elements("BinderItem"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch ((string?)item.Attribute("Type"))
            {
                case "DraftFolder":
                    foreach (var child in Children(item))
                    {
                        imported.Body.Add(MapDraft(child, files, underChapter: false, underPart: false));
                    }

                    break;
                case "TrashFolder":
                    break;
                default:
                    skipped += CollectResearch(item, files, imported);
                    break;
            }
        }

        if (skipped > 0)
        {
            imported.Warnings.Add($"{skipped} research item{(skipped == 1 ? "" : "s")} (web archives or very large files) weren't imported.");
        }

        if (options.SplitAtSceneBreaks)
        {
            // Scrivener writers often keep several scenes in one document, separated by "#" or "* * *".
            foreach (var node in imported.Body.SelectMany(n => n.SelfAndDescendants()).Where(n => n.Type == ManuscriptNodeType.Chapter && n.Children.Count == 0).ToList())
            {
                SplitChapter(node);
            }
        }

        return Task.FromResult(imported);
    }

    private static ImportedNode MapDraft(XElement item, ProjectFiles files, bool underChapter, bool underPart)
    {
        var children = Children(item).ToList();
        var type = (children.Count > 0, underChapter) switch
        {
            (true, false) when !underPart && children.Any(c => Children(c).Any()) => ManuscriptNodeType.Part,
            (_, false) => ManuscriptNodeType.Chapter,
            (true, true) => ManuscriptNodeType.Folder,
            _ => ManuscriptNodeType.Scene,
        };

        var node = new ImportedNode
        {
            Type = type,
            Title = TitleOf(item),
            Blocks = files.Text(item, "content"),
            Summary = files.Synopsis(item),
        };
        var notes = files.Text(item, "notes");
        if (!Pm.IsEmpty(notes))
        {
            node.Notes = notes;
        }

        foreach (var child in children)
        {
            node.Children.Add(MapDraft(child, files, underChapter || type == ManuscriptNodeType.Chapter, underPart || type == ManuscriptNodeType.Part));
        }

        return node;
    }

    /// <summary>Adds research items for this binder item and everything beneath it; returns how many were skipped.</summary>
    private static int CollectResearch(XElement item, ProjectFiles files, ImportedManuscript imported)
    {
        var skipped = 0;
        var title = TitleOf(item);
        switch ((string?)item.Attribute("Type"))
        {
            case "PDF" or "Image" or "Other":
                if (files.Media(item) is { } media)
                {
                    if (media.Length > MaxResearchFileBytes)
                    {
                        skipped++;
                        break;
                    }

                    imported.Research.Add(new ImportedResearch
                    {
                        Kind = (string?)item.Attribute("Type") switch { "PDF" => ResearchKind.Pdf, "Image" => ResearchKind.Image, _ => ResearchKind.File },
                        Title = title,
                        FileName = $"{title}{Path.GetExtension(media.Name)}",
                        Data = files.Read(media),
                        Notes = files.Text(item, "notes"),
                    });
                }

                break;
            case "WebArchive":
                skipped++;
                break;
            default:
                // Text documents and folders: keep any text they hold as a note.
                var text = files.Text(item, "content");
                var notes = files.Text(item, "notes");
                if (!Pm.IsEmpty(text) || !Pm.IsEmpty(notes))
                {
                    imported.Research.Add(new ImportedResearch
                    {
                        Kind = ResearchKind.Note,
                        Title = title,
                        Notes = Pm.IsEmpty(notes) ? text : [.. text, Pm.HorizontalRule(), .. notes],
                    });
                }

                break;
        }

        foreach (var child in Children(item))
        {
            skipped += CollectResearch(child, files, imported);
        }

        return skipped;
    }

    private static void SplitChapter(ImportedNode chapter)
    {
        if (!chapter.Blocks.Any(ImportStructure.IsSceneBreak))
        {
            return;
        }

        // Reuse the shared scene-break splitting by running the chapter's blocks through the structurer on their own.
        var scratch = new ImportedManuscript();
        ImportStructure.Build(scratch, chapter.Blocks, new ImportOptions { SplitAtHeadings = false, SplitAtSceneBreaks = true }, chapter.Title);
        var built = scratch.Body.LastOrDefault();
        if (built is { Children.Count: > 0 })
        {
            chapter.Blocks = built.Blocks;
            chapter.Children.AddRange(built.Children);
        }
    }

    /// <summary>Zips made by Windows PowerShell's Compress-Archive store paths with backslashes.</summary>
    private static string PathOf(ZipArchiveEntry entry) => entry.FullName.Replace('\\', '/');

    private static IEnumerable<XElement> Children(XElement item) =>
        item.Element("Children")?.Elements("BinderItem") ?? [];

    private static string TitleOf(XElement item) =>
        ((string?)item.Element("Title"))?.Trim() is { Length: > 0 } title ? title : "Untitled";

    /// <summary>Finds an item's files in Scrivener 3 (Files/Data/{UUID}/) or Scrivener 2 (Files/Docs/{ID}) layout.</summary>
    private sealed class ProjectFiles
    {
        private readonly Dictionary<string, ZipArchiveEntry> entries;
        private readonly string root;

        public ProjectFiles(ZipArchive zip, string root)
        {
            this.root = root;
            entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries.Where(e => PathOf(e).StartsWith(root, StringComparison.OrdinalIgnoreCase)))
            {
                entries.TryAdd(PathOf(entry), entry);
            }
        }

        /// <summary>"content" or "notes" as editor blocks.</summary>
        public List<PmNode> Text(XElement item, string part)
        {
            var entry = Find(item, part == "content" ? ["content.rtf"] : ["notes.rtf"], part == "content" ? [".rtf"] : ["_notes.rtf"]);
            return entry is null ? [] : TextFiles.RtfToBlocks(TextFiles.ReadRtf(Read(entry)));
        }

        public string? Synopsis(XElement item)
        {
            var entry = Find(item, ["synopsis.txt"], ["_synopsis.txt"]);
            if (entry is null)
            {
                return null;
            }

            var text = TextFiles.Decode(Read(entry)).Trim();
            return text.Length == 0 ? null : text;
        }

        /// <summary>The imported file of a PDF, image or other research item.</summary>
        public ZipArchiveEntry? Media(XElement item)
        {
            if ((string?)item.Attribute("UUID") is { } uuid)
            {
                var folder = $"{root}Files/Data/{uuid}/";
                return entries.Values.FirstOrDefault(e =>
                    PathOf(e).StartsWith(folder, StringComparison.OrdinalIgnoreCase)
                    && e.Name.StartsWith("content.", StringComparison.OrdinalIgnoreCase)
                    && !e.Name.EndsWith(".rtf", StringComparison.OrdinalIgnoreCase));
            }

            if ((string?)item.Attribute("ID") is { } id)
            {
                var prefix = $"{root}Files/Docs/{id}.";
                return entries.Values.FirstOrDefault(e =>
                    PathOf(e).StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !PathOf(e).EndsWith(".rtf", StringComparison.OrdinalIgnoreCase));
            }

            return null;
        }

        public byte[] Read(ZipArchiveEntry entry)
        {
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }

        private ZipArchiveEntry? Find(XElement item, string[] v3Names, string[] v2Suffixes)
        {
            if ((string?)item.Attribute("UUID") is { } uuid)
            {
                foreach (var name in v3Names)
                {
                    if (entries.TryGetValue($"{root}Files/Data/{uuid}/{name}", out var entry))
                    {
                        return entry;
                    }
                }
            }

            if ((string?)item.Attribute("ID") is { } id)
            {
                foreach (var suffix in v2Suffixes)
                {
                    if (entries.TryGetValue($"{root}Files/Docs/{id}{suffix}", out var entry))
                    {
                        return entry;
                    }
                }
            }

            return null;
        }
    }
}
