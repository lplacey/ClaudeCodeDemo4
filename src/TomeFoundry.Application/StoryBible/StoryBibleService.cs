using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TomeFoundry.Application.Abstractions;
using TomeFoundry.Application.Authorization;
using TomeFoundry.Application.Manuscript;
using TomeFoundry.Application.Media;
using TomeFoundry.Application.Search;
using TomeFoundry.Domain.StoryBible;

namespace TomeFoundry.Application.StoryBible;

/// <summary>
/// The Story Bible (catalog 6.1): characters (5.1, 5.2, 5.5), locations (6.3–6.5), objects, plots and themes, each with
/// profile fields, rich-text notes and a picture. Every call is authorized against the owning project.
/// </summary>
public sealed class StoryBibleService(IAppDbContext db, IProjectAuthorizer authorizer, MediaService media, ISearchIndex searchIndex)
{
    public const int MaxFields = 60;
    public const int MaxFieldValueLength = 4000;
    private const int PreviewLength = 160;

    // ---------------------------------------------------------------- reading

    /// <summary>Elements in their saved order, optionally of one type. Stashed elements are left out unless asked for.</summary>
    public async Task<IReadOnlyList<StoryElementSummary>> ListAsync(
        Guid projectId, StoryElementType? type = null, bool stashed = false, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.View, cancellationToken);
        var query = db.StoryElements.AsNoTracking().Where(e => e.ProjectId == projectId && e.IsStashed == stashed);
        if (type is { } t)
        {
            query = query.Where(e => e.Type == t);
        }

        var rows = await query
            .OrderBy(e => e.Type).ThenBy(e => e.SortOrder).ThenBy(e => e.Name)
            .Select(e => new
            {
                e.Id, e.Type, e.Name, e.Tagline, e.ImageMediaId, e.IsStashed, e.UpdatedUtc,
                HasNotes = e.PlainText != "",
                Preview = e.PlainText.Length > PreviewLength ? e.PlainText.Substring(0, PreviewLength) : e.PlainText,
            })
            .ToListAsync(cancellationToken);
        return rows.Select(e => new StoryElementSummary(e.Id, projectId, e.Type, e.Name, e.Tagline, e.ImageMediaId, e.HasNotes,
            e.Preview.ReplaceLineEndings(" ").Trim(), e.IsStashed, e.UpdatedUtc)).ToList();
    }

    public async Task<StoryElementDetails> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var element = await LoadAsync(id, ProjectPermission.View, tracked: false, cancellationToken);
        return new StoryElementDetails(element.Id, element.ProjectId, element.Type, element.Name, element.Tagline,
            ReadFields(element.FieldsJson), element.ContentJson, element.ImageMediaId, element.IsStashed, element.UpdatedUtc);
    }

    // ---------------------------------------------------------------- changing

    /// <summary>A new element at the end of its type's list, with the type's starting fields.</summary>
    public async Task<Guid> CreateAsync(Guid projectId, StoryElementType type, string? name = null, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.Edit, cancellationToken);
        var count = await db.StoryElements.CountAsync(e => e.ProjectId == projectId && e.Type == type, cancellationToken);
        var element = new StoryElement
        {
            Id = ManuscriptService.NewId(),
            ProjectId = projectId,
            Type = type,
            Name = Clean(name, 200) ?? $"New {type.Label().ToLowerInvariant()}",
            FieldsJson = WriteFields(type.DefaultFields().Select(f => new StoryField { Name = f })),
            SortOrder = count,
        };
        db.StoryElements.Add(element);
        await db.SaveChangesAsync(cancellationToken);
        searchIndex.Upsert(SearchDocuments.ForStoryElement(element));
        return element.Id;
    }

    public async Task UpdateAsync(Guid id, StoryElementInput input, CancellationToken cancellationToken = default)
    {
        var element = await LoadAsync(id, ProjectPermission.Edit, tracked: true, cancellationToken);
        var name = Clean(input.Name, 200) ?? throw new AppValidationException("A name is required.");
        var tagline = Clean(input.Tagline, 200);
        var fields = WriteFields(input.Fields);
        await ConcurrencyRetry.SaveAsync(db, element, e =>
        {
            e.Name = name;
            e.Tagline = tagline;
            e.FieldsJson = fields;
        }, cancellationToken);
        searchIndex.Upsert(SearchDocuments.ForStoryElement(element));
    }

    /// <summary>Autosave target for the element's notes.</summary>
    public async Task<DateTimeOffset> SaveContentAsync(Guid id, ContentUpdate update, CancellationToken cancellationToken = default)
    {
        var element = await LoadAsync(id, ProjectPermission.Edit, tracked: true, cancellationToken);
        ManuscriptService.ValidateDocument(update);
        await ConcurrencyRetry.SaveAsync(db, element, e =>
        {
            e.ContentJson = update.ContentJson;
            e.PlainText = update.PlainText ?? "";
            e.UpdatedUtc = DateTimeOffset.UtcNow;
        }, cancellationToken);
        searchIndex.Upsert(SearchDocuments.ForStoryElement(element));
        return element.UpdatedUtc;
    }

    /// <summary>Sets the portrait or reference picture (catalog 5.5, 6.5), replacing any previous one.</summary>
    public async Task<Guid> SetImageAsync(Guid id, Stream content, string fileName, CancellationToken cancellationToken = default)
    {
        var element = await LoadAsync(id, ProjectPermission.Edit, tracked: true, cancellationToken);
        var asset = await media.SaveImageAsync(element.ProjectId, content, fileName, cancellationToken);
        var previous = element.ImageMediaId;
        await ConcurrencyRetry.SaveAsync(db, element, e => e.ImageMediaId = asset.Id, cancellationToken);
        if (previous is { } old)
        {
            await media.DeleteAsync(old, cancellationToken);
        }

        return asset.Id;
    }

    public async Task RemoveImageAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var element = await LoadAsync(id, ProjectPermission.Edit, tracked: true, cancellationToken);
        if (element.ImageMediaId is { } old)
        {
            element.ImageMediaId = null;
            await db.SaveChangesAsync(cancellationToken);
            await media.DeleteAsync(old, cancellationToken);
        }
    }

    /// <summary>Moves an element to a new position within its type's list.</summary>
    public async Task MoveAsync(Guid id, int index, CancellationToken cancellationToken = default)
    {
        var element = await LoadAsync(id, ProjectPermission.Edit, tracked: true, cancellationToken);
        var siblings = await db.StoryElements
            .Where(e => e.ProjectId == element.ProjectId && e.Type == element.Type && !e.IsStashed && e.Id != id)
            .OrderBy(e => e.SortOrder).ThenBy(e => e.Name)
            .ToListAsync(cancellationToken);
        siblings.Insert(Math.Clamp(index, 0, siblings.Count), element);
        for (var i = 0; i < siblings.Count; i++)
        {
            siblings[i].SortOrder = i;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Moves an element to the Stash (catalog 4.26, alternative plots) or back to the end of its list.</summary>
    public async Task SetStashedAsync(Guid id, bool stashed, CancellationToken cancellationToken = default)
    {
        var element = await LoadAsync(id, ProjectPermission.Edit, tracked: true, cancellationToken);
        if (element.IsStashed == stashed)
        {
            return;
        }

        element.IsStashed = stashed;
        if (!stashed)
        {
            element.SortOrder = await db.StoryElements.CountAsync(
                e => e.ProjectId == element.ProjectId && e.Type == element.Type && !e.IsStashed && e.Id != id, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var element = await LoadAsync(id, ProjectPermission.Edit, tracked: true, cancellationToken);
        db.StoryElements.Remove(element);
        await db.SaveChangesAsync(cancellationToken);
        searchIndex.Delete(id);
        if (element.ImageMediaId is { } image)
        {
            await media.DeleteAsync(image, cancellationToken);
        }
    }

    // ---------------------------------------------------------------- templates

    /// <summary>Adds elements from a project template. Returns how many were created.</summary>
    internal async Task<int> AddFromTemplateAsync(Guid projectId, IEnumerable<NewStoryElement> elements, CancellationToken cancellationToken = default)
    {
        await authorizer.EnsureAsync(projectId, ProjectPermission.Edit, cancellationToken);
        var added = new List<StoryElement>();
        foreach (var (type, name, tagline, fields, notes) in elements)
        {
            var element = new StoryElement
            {
                Id = ManuscriptService.NewId(),
                ProjectId = projectId,
                Type = type,
                Name = Clean(name, 200) ?? type.Label(),
                Tagline = Clean(tagline, 200),
                FieldsJson = WriteFields(fields.Count > 0 ? fields : type.DefaultFields().Select(f => new StoryField { Name = f })),
                SortOrder = added.Count(e => e.Type == type),
            };
            if (notes is not null)
            {
                ManuscriptService.ValidateDocument(notes);
                element.ContentJson = notes.ContentJson;
                element.PlainText = notes.PlainText;
            }

            db.StoryElements.Add(element);
            added.Add(element);
        }

        await db.SaveChangesAsync(cancellationToken);
        searchIndex.UpsertMany(added.Select(SearchDocuments.ForStoryElement));
        return added.Count;
    }

    // ---------------------------------------------------------------- internals

    internal static IReadOnlyList<StoryField> ReadFields(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<StoryField>>(json, JsonSerializerOptions.Web) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Trims fields, drops ones with neither a name nor a value, and enforces the limits.</summary>
    internal static string WriteFields(IEnumerable<StoryField> fields)
    {
        var cleaned = fields
            .Select(f => new StoryField { Name = Clean(f.Name, 100) ?? "", Value = (f.Value ?? "").Trim() })
            .Where(f => f.Name.Length > 0 || f.Value.Length > 0)
            .ToList();
        if (cleaned.Count > MaxFields)
        {
            throw new AppValidationException($"A profile can have up to {MaxFields} fields.");
        }

        if (cleaned.Any(f => f.Value.Length > MaxFieldValueLength))
        {
            throw new AppValidationException($"A field can hold up to {MaxFieldValueLength:N0} characters. Use the notes for longer text.");
        }

        return JsonSerializer.Serialize(cleaned, JsonSerializerOptions.Web);
    }

    private async Task<StoryElement> LoadAsync(Guid id, ProjectPermission permission, bool tracked, CancellationToken cancellationToken)
    {
        var query = tracked ? db.StoryElements : db.StoryElements.AsNoTracking();
        var element = await query.FirstOrDefaultAsync(e => e.Id == id, cancellationToken)
            ?? throw new NotFoundException("The Story Bible entry doesn't exist.");
        await authorizer.EnsureAsync(element.ProjectId, permission, cancellationToken);
        return element;
    }

    private static string? Clean(string? value, int maxLength)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length <= maxLength ? text : text[..maxLength];
    }
}
