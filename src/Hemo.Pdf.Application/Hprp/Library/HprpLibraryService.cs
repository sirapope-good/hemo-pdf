using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Hemo.Pdf.Application.Hprp.Store;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Header;
using Hemo.Pdf.Core.Hprp.Library;
using Hemo.Pdf.Core.Hprp.Table;

namespace Hemo.Pdf.Application.Hprp.Library;

public sealed class HprpLibraryCreateRequest
{
    public string Kind { get; set; } = "";
    public string Id { get; set; } = "";
    public string? DisplayName { get; set; }
    public string? Category { get; set; }

    /// <summary>Optional starting content; a minimal blank item of the kind when omitted.</summary>
    public JsonElement? Content { get; set; }

    public JsonElement? Sample { get; set; }
    public string? Note { get; set; }
}

public sealed class HprpLibrarySaveRequest
{
    public JsonElement? Content { get; set; }

    /// <summary>Replaces the item's sample; omitted = keep. Use <see cref="ClearSample"/> to remove it.</summary>
    public JsonElement? Sample { get; set; }

    public bool ClearSample { get; set; }
    public string? DisplayName { get; set; }
    public string? Category { get; set; }
    public string? Note { get; set; }
}

public sealed class HprpLibraryDuplicateRequest
{
    public string NewId { get; set; } = "";
    public string? DisplayName { get; set; }
    public string? Category { get; set; }
    public string? Note { get; set; }
}

public sealed class HprpLibraryListItem
{
    public required string Kind { get; init; }
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public string Category { get; init; } = "";
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary><c>db</c> (shared library) or <c>file</c> (seed not imported yet).</summary>
    public required string Layer { get; init; }

    public required string Status { get; init; }
    public int? Revision { get; init; }
    public long? RevisionId { get; init; }
    public string? LastEditor { get; init; }
    public DateTimeOffset? LastEditedAt { get; init; }
    public string? LastSummary { get; init; }
    public bool HasSample { get; init; }

    /// <summary>File seed path for <c>file</c> items, or the seed the DB item came from (if it still exists).</summary>
    public string? FileSource { get; init; }

    public int UsageCount { get; init; }
    public int? ElementCount { get; init; }
}

public sealed class HprpLibraryItemDetail
{
    public required HprpLibraryListItem Item { get; init; }
    public required JsonElement Content { get; init; }
    public JsonElement? Sample { get; init; }
}

/// <summary>A template layer that references a library item.</summary>
public sealed class HprpLibraryUsage
{
    public required string TemplateId { get; init; }
    public required string Variant { get; init; }
    public required string DisplayName { get; init; }

    /// <summary><c>file</c>, <c>global</c> or <c>tenant</c>.</summary>
    public required string Layer { get; init; }

    public string? TenantCode { get; init; }
    public int? Revision { get; init; }
    public IReadOnlyList<string> ElementPaths { get; init; } = [];
    public IReadOnlyList<string> Via { get; init; } = [];
}

public sealed class HprpLibraryCategory
{
    public required string Code { get; init; }
    public string? DisplayName { get; init; }

    /// <summary><c>registry</c> (added in Studio), <c>builtin</c>, or <c>item</c> (only used by items).</summary>
    public required string Source { get; init; }

    public int ItemCount { get; init; }
}

public sealed class HprpLibrarySeedImportResult
{
    public List<string> Imported { get; } = [];
    public List<string> Skipped { get; } = [];
    public List<string> Failed { get; } = [];
}

public sealed class HprpLibraryConflictException(string message) : Exception(message);

/// <summary>
/// Shared library (HEM-1074 Phase 4): one DB-backed, versioned store of tables, headers and fragments for every
/// report. File presets (<c>assets/templates/presets</c>, <c>packages/library</c>) stay as read-only seeds; the
/// first edit of a seed (or an explicit import) creates its DB item. Rendering reads the same store through
/// <see cref="IHprpLibraryOverlay"/>.
/// </summary>
public sealed class HprpLibraryService
{
    public const string DbLayer = "db";
    public const string FileLayer = "file";

    /// <summary>Folder for library sample payloads in the repo seed layout (<c>presets/samples/{kind}/{id}.json</c>).</summary>
    public const string SeedSamplesFolder = "presets/samples";

    public static readonly IReadOnlyList<HprpLibraryCategory> BuiltinCategories =
    [
        new() { Code = "header", DisplayName = "หัวรายงาน", Source = "builtin" },
        new() { Code = "table", DisplayName = "ตาราง", Source = "builtin" },
        new() { Code = "text", DisplayName = "ข้อความ", Source = "builtin" },
        new() { Code = "footer", DisplayName = "ท้ายรายงาน / ลายเซ็น", Source = "builtin" },
        new() { Code = "group", DisplayName = "กลุ่ม element", Source = "builtin" },
    ];

    private static readonly Regex SafeId = new("^[A-Za-z0-9][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant);
    private static readonly Regex SafeCategory = new("^[a-z0-9][a-z0-9_-]{0,63}$", RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions StoreJson = new(HprpJson.Options)
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly IHprpLibraryStore _store;
    private readonly IHprpLibraryOverlay _overlay;
    private readonly HprpTablePresetStore _tables;
    private readonly HprpHeaderPresetStore _headers;
    private readonly HprpFragmentPresetStore _fragments;
    private readonly LayeredHprpTemplateStore _templates;
    private readonly string _templatesRoot;

    public HprpLibraryService(
        IHprpLibraryStore store,
        IHprpLibraryOverlay overlay,
        HprpTablePresetStore tables,
        HprpHeaderPresetStore headers,
        HprpFragmentPresetStore fragments,
        LayeredHprpTemplateStore templates,
        HprpPackService pack)
    {
        _store = store;
        _overlay = overlay;
        _tables = tables;
        _headers = headers;
        _fragments = fragments;
        _templates = templates;
        _templatesRoot = pack.TemplatesRoot;
    }

    // ---- ids -------------------------------------------------------------------------------------------------

    public static string Kind(string? kind) =>
        HprpLibraryKinds.Normalize(kind)
        ?? throw new PdfGenerationBadRequestException($"Unknown library kind '{kind}' (tables | headers | fragments).");

    public static string ItemId(string kind, string? id)
    {
        var value = (id ?? "").Trim();
        if (kind == HprpLibraryKinds.Headers && value.Length > 0)
            value = HprpHeaderPresetStore.CanonicalId(value);
        if (value.Length is 0 or > 128 || !SafeId.IsMatch(value))
            throw new PdfGenerationBadRequestException($"Invalid library id '{id}' (letters, digits, '-', '_', '.').");
        return value;
    }

    public static string Category(string? category)
    {
        var value = (category ?? "").Trim().ToLowerInvariant();
        if (value.Length == 0)
            return "";
        if (!SafeCategory.IsMatch(value))
            throw new PdfGenerationBadRequestException($"Invalid category code '{category}' (a-z, 0-9, '-', '_').");
        return value;
    }

    public string CanonicalHeaderId(string id) => HprpHeaderPresetStore.CanonicalId(id);

    // ---- read ------------------------------------------------------------------------------------------------

    public IReadOnlyList<HprpLibraryListItem> List(
        string? kind = null,
        bool includeArchived = false,
        string? category = null,
        string? search = null)
    {
        var kinds = string.IsNullOrWhiteSpace(kind) ? HprpLibraryKinds.All : [Kind(kind)];
        var usage = UsageIndex();
        var categoryFilter = string.IsNullOrWhiteSpace(category) ? null : category.Trim().ToLowerInvariant();
        var q = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var list = new List<HprpLibraryListItem>();

        foreach (var k in kinds)
        {
            var heads = _overlay.Heads(k).ToDictionary(h => h.ItemId, StringComparer.OrdinalIgnoreCase);
            foreach (var head in heads.Values)
                list.Add(FromHead(head, usage));

            foreach (var file in FileItems(k))
            {
                if (heads.ContainsKey(file.Id))
                    continue;
                list.Add(new HprpLibraryListItem
                {
                    Kind = k,
                    Id = file.Id,
                    DisplayName = file.DisplayName,
                    Tags = file.Tags,
                    Layer = FileLayer,
                    Status = HprpLibraryStatuses.Active,
                    HasSample = ReadSeedSample(k, file.Id) is not null,
                    FileSource = RelativeSource(FileSourcePath(k, file.Id)),
                    UsageCount = UsageCount(usage, k, file.Id),
                    ElementCount = file.ElementCount,
                });
            }
        }

        return list
            .Where(i => includeArchived || i.Status != HprpLibraryStatuses.Archived)
            .Where(i => categoryFilter is null
                || string.Equals(i.Category, categoryFilter == "-" ? "" : categoryFilter, StringComparison.Ordinal))
            .Where(i => q is null
                || i.Id.Contains(q, StringComparison.OrdinalIgnoreCase)
                || i.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || i.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(i => i.Kind, StringComparer.Ordinal)
            .ThenBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public HprpLibraryItemDetail? Get(string kind, string id)
    {
        var k = Kind(kind);
        var itemId = ItemId(k, id);
        var head = Head(k, itemId);
        if (head is not null)
        {
            return new HprpLibraryItemDetail
            {
                Item = FromHead(head, UsageIndex()),
                Content = Parse(head.Content!),
                Sample = head.Sample is null ? null : Parse(head.Sample),
            };
        }

        var file = ReadFileContent(k, itemId);
        if (file is null)
            return null;

        var meta = FileItems(k).FirstOrDefault(f => string.Equals(f.Id, itemId, StringComparison.OrdinalIgnoreCase));
        return new HprpLibraryItemDetail
        {
            Item = new HprpLibraryListItem
            {
                Kind = k,
                Id = itemId,
                DisplayName = meta?.DisplayName ?? itemId,
                Tags = meta?.Tags ?? [],
                Layer = FileLayer,
                Status = HprpLibraryStatuses.Active,
                HasSample = ReadSeedSample(k, itemId) is not null,
                FileSource = RelativeSource(FileSourcePath(k, itemId)),
                UsageCount = UsageCount(UsageIndex(), k, itemId),
                ElementCount = meta?.ElementCount,
            },
            Content = file.Value,
            Sample = ReadSeedSample(k, itemId),
        };
    }

    /// <summary>Content that renders for (kind, id): DB head (archived included), else the file seed.</summary>
    public (JsonElement Content, HprpLibraryRevision? Head)? Resolve(string kind, string id)
    {
        var k = Kind(kind);
        var itemId = ItemId(k, id);
        var head = Head(k, itemId);
        if (head?.Content is not null)
            return (Parse(head.Content), head);
        var file = ReadFileContent(k, itemId);
        return file is null ? null : (file.Value, null);
    }

    public bool Exists(string kind, string id)
    {
        var k = Kind(kind);
        string itemId;
        try
        {
            itemId = ItemId(k, id);
        }
        catch (PdfGenerationBadRequestException)
        {
            return false;
        }

        return Head(k, itemId) is not null || FileSourcePath(k, itemId) is not null;
    }

    /// <summary>Sample for previewing the item: its own sample, else null (callers fall back).</summary>
    public JsonElement? Sample(string kind, string id)
    {
        var k = Kind(kind);
        var itemId = ItemId(k, id);
        var head = Head(k, itemId);
        if (head is not null)
            return head.Sample is null ? null : Parse(head.Sample);
        return ReadSeedSample(k, itemId);
    }

    public IReadOnlyList<HprpLibraryRevision> Revisions(HprpLibraryRevisionQuery query) => _store.List(query);

    public int CountRevisions(HprpLibraryRevisionQuery query) => _store.Count(query);

    public HprpLibraryRevision? Revision(long id) => _store.GetById(id);

    // ---- write -----------------------------------------------------------------------------------------------

    public HprpLibraryRevision Create(HprpLibraryCreateRequest request, string user)
    {
        var k = Kind(request.Kind);
        var itemId = ItemId(k, request.Id);
        if (Exists(k, itemId))
            throw new HprpLibraryConflictException($"Library {k}/{itemId} already exists.");

        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? itemId : request.DisplayName.Trim();
        var content = request.Content is { ValueKind: JsonValueKind.Object } given
            ? Normalize(k, itemId, given, displayName)
            : Normalize(k, itemId, Blank(k, itemId, displayName), displayName);

        var revision = _store.Append(new HprpNewLibraryRevision
        {
            Kind = k,
            ItemId = itemId,
            Action = HprpLibraryActions.Create,
            DisplayName = displayName,
            Category = Category(request.Category),
            Content = content,
            Sample = SampleText(request.Sample),
            ChangeSummary = request.Content is null ? "created (blank)" : "created",
            Note = request.Note,
            CreatedBy = User(user),
        });
        _overlay.Invalidate();
        return revision;
    }

    /// <summary>Appends a save. A file seed without a DB item gets its first DB revision here.</summary>
    public HprpLibraryRevision Save(string kind, string id, HprpLibrarySaveRequest request, string user)
    {
        var k = Kind(kind);
        var itemId = ItemId(k, id);
        var head = Head(k, itemId);
        JsonElement? before = head?.Content is not null ? Parse(head.Content) : ReadFileContent(k, itemId);
        if (before is null && request.Content is null)
            throw new KeyNotFoundException($"Library {k}/{itemId} not found.");

        var displayName = !string.IsNullOrWhiteSpace(request.DisplayName)
            ? request.DisplayName.Trim()
            : head?.DisplayName is { Length: > 0 } existing
                ? existing
                : DisplayNameOf(request.Content ?? before!.Value) ?? itemId;
        var category = request.Category is null ? head?.Category ?? "" : Category(request.Category);
        var content = Normalize(k, itemId, request.Content ?? before!.Value, displayName);

        string? sample = head?.Sample ?? (head is null ? SampleText(ReadSeedSample(k, itemId)) : null);
        var sampleChanged = false;
        if (request.ClearSample)
        {
            sampleChanged = sample is not null;
            sample = null;
        }
        else if (request.Sample is { } s && s.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            var text = SampleText(s);
            sampleChanged = !string.Equals(text, sample, StringComparison.Ordinal);
            sample = text;
        }

        var summary = Describe(before, Parse(content));
        var bits = new List<string>();
        if (head is null && before is not null)
            bits.Add("first DB edit of file seed");
        else if (head is null)
            bits.Add("created");
        bits.Add(summary);
        if (head is not null && !string.Equals(head.Category, category, StringComparison.Ordinal))
            bits.Add($"category: {(head.Category.Length == 0 ? "-" : head.Category)} → {(category.Length == 0 ? "-" : category)}");
        if (sampleChanged)
            bits.Add(sample is null ? "sample removed" : "sample data updated");

        var revision = _store.Append(new HprpNewLibraryRevision
        {
            Kind = k,
            ItemId = itemId,
            Action = head is null && before is null ? HprpLibraryActions.Create : HprpLibraryActions.Save,
            Status = head?.Status ?? HprpLibraryStatuses.Active,
            DisplayName = displayName,
            Category = category,
            Content = content,
            Sample = sample,
            ChangeSummary = string.Join("; ", bits.Where(b => b.Length > 0)),
            Note = request.Note,
            CreatedBy = User(user),
        });
        _overlay.Invalidate();
        return revision;
    }

    public HprpLibraryRevision Duplicate(string kind, string id, HprpLibraryDuplicateRequest request, string user)
    {
        var k = Kind(kind);
        var sourceId = ItemId(k, id);
        var resolved = Resolve(k, sourceId) ?? throw new KeyNotFoundException($"Library {k}/{sourceId} not found.");
        var newId = ItemId(k, request.NewId);
        if (Exists(k, newId))
            throw new HprpLibraryConflictException($"Library {k}/{newId} already exists.");

        var displayName = string.IsNullOrWhiteSpace(request.DisplayName)
            ? (DisplayNameOf(resolved.Content) ?? sourceId) + " (สำเนา)"
            : request.DisplayName.Trim();
        var sample = resolved.Head?.Sample ?? SampleText(ReadSeedSample(k, sourceId));
        var revision = _store.Append(new HprpNewLibraryRevision
        {
            Kind = k,
            ItemId = newId,
            Action = HprpLibraryActions.Create,
            DisplayName = displayName,
            Category = request.Category is null ? resolved.Head?.Category ?? "" : Category(request.Category),
            Content = Normalize(k, newId, resolved.Content, displayName),
            Sample = sample,
            ChangeSummary = $"duplicated from {sourceId}" + (resolved.Head is null ? " (file seed)" : $" r{resolved.Head.Revision}"),
            Note = request.Note,
            CreatedBy = User(user),
        });
        _overlay.Invalidate();
        return revision;
    }

    /// <summary>Soft delete. Templates that still reference the item keep rendering it; pickers hide it.</summary>
    public HprpLibraryRevision Archive(string kind, string id, string user, string? note = null) =>
        SetStatus(kind, id, HprpLibraryStatuses.Archived, HprpLibraryActions.Archive, user, note);

    public HprpLibraryRevision Restore(string kind, string id, string user, string? note = null) =>
        SetStatus(kind, id, HprpLibraryStatuses.Active, HprpLibraryActions.Restore, user, note);

    public HprpLibraryRevision Revert(long revisionId, string user, string? note = null)
    {
        var target = _store.GetById(revisionId) ?? throw new KeyNotFoundException($"Library revision {revisionId} not found.");
        var head = _store.GetHead(target.Kind, target.ItemId)!;
        var revision = _store.Append(new HprpNewLibraryRevision
        {
            Kind = target.Kind,
            ItemId = target.ItemId,
            Action = HprpLibraryActions.Revert,
            Status = head.Status,
            DisplayName = target.DisplayName,
            Category = target.Category,
            Content = target.Content!,
            Sample = target.Sample,
            SourceRevision = target.Revision,
            ChangeSummary = $"revert to r{target.Revision}: " + Describe(Parse(head.Content!), Parse(target.Content!)),
            Note = note,
            CreatedBy = User(user),
        });
        _overlay.Invalidate();
        return revision;
    }

    /// <summary>
    /// Copies file presets into the shared library (one <c>import</c> revision each). Items that already have a DB
    /// item are skipped; <paramref name="kind"/> limits the import to one kind.
    /// </summary>
    public HprpLibrarySeedImportResult ImportFileSeeds(string user, string? kind = null)
    {
        var result = new HprpLibrarySeedImportResult();
        var kinds = string.IsNullOrWhiteSpace(kind) ? HprpLibraryKinds.All : [Kind(kind)];
        foreach (var k in kinds)
        {
            foreach (var file in FileItems(k))
            {
                var key = $"{k}/{file.Id}";
                if (Head(k, file.Id) is not null)
                {
                    result.Skipped.Add(key);
                    continue;
                }

                var content = ReadFileContent(k, file.Id);
                if (content is null)
                {
                    result.Failed.Add(key);
                    continue;
                }

                try
                {
                    _store.Append(new HprpNewLibraryRevision
                    {
                        Kind = k,
                        ItemId = file.Id,
                        Action = HprpLibraryActions.Import,
                        DisplayName = file.DisplayName,
                        Category = DefaultCategory(k),
                        Content = Normalize(k, file.Id, content.Value, file.DisplayName),
                        Sample = SampleText(ReadSeedSample(k, file.Id)),
                        ChangeSummary = "imported from file seed " + RelativeSource(FileSourcePath(k, file.Id)),
                        CreatedBy = User(user),
                    });
                    result.Imported.Add(key);
                }
                catch (PdfGenerationBadRequestException)
                {
                    result.Failed.Add(key);
                }
            }
        }

        _overlay.Invalidate();
        return result;
    }

    /// <summary>Adds an item that arrived embedded in a .hprp (new id, or the suffixed id of a keep-both conflict).</summary>
    public HprpLibraryRevision ImportEmbedded(HprpEmbeddedLibraryItem item, string itemId, string user, string source)
    {
        var k = Kind(item.Kind);
        var id = ItemId(k, itemId);
        var displayName = item.DisplayName ?? DisplayNameOf(item.Content) ?? id;
        var revision = _store.Append(new HprpNewLibraryRevision
        {
            Kind = k,
            ItemId = id,
            Action = HprpLibraryActions.Import,
            DisplayName = displayName,
            Category = SafeCategoryOrEmpty(item.Category),
            Content = Normalize(k, id, item.Content, displayName),
            ChangeSummary = $"imported from {source}"
                + (string.Equals(id, item.Id, StringComparison.OrdinalIgnoreCase) ? "" : $" (embedded id {item.Id})")
                + (item.Revision is { } r ? $", exported r{r}" : ""),
            CreatedBy = User(user),
        });
        _overlay.Invalidate();
        return revision;
    }

    // ---- categories ------------------------------------------------------------------------------------------

    public IReadOnlyList<HprpLibraryCategory> Categories()
    {
        var registry = _store.ListCategoryState();
        var removed = registry.Where(e => e.Action == HprpTenantRegistryActions.Remove)
            .Select(e => e.Code).ToHashSet(StringComparer.Ordinal);
        var counts = _overlay.Heads(HprpLibraryKinds.Tables)
            .Concat(_overlay.Heads(HprpLibraryKinds.Headers))
            .Concat(_overlay.Heads(HprpLibraryKinds.Fragments))
            .Where(h => !h.IsArchived)
            .GroupBy(h => h.Category, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        var map = new Dictionary<string, HprpLibraryCategory>(StringComparer.Ordinal);
        foreach (var builtin in BuiltinCategories)
        {
            if (!removed.Contains(builtin.Code))
                map[builtin.Code] = builtin;
        }

        foreach (var entry in registry.Where(e => e.Action == HprpTenantRegistryActions.Add))
            map[entry.Code] = new HprpLibraryCategory { Code = entry.Code, DisplayName = entry.DisplayName, Source = "registry" };

        foreach (var code in counts.Keys.Where(c => c.Length > 0 && !map.ContainsKey(c)))
            map[code] = new HprpLibraryCategory { Code = code, Source = "item" };

        return map.Values
            .Select(c => new HprpLibraryCategory
            {
                Code = c.Code,
                DisplayName = c.DisplayName,
                Source = c.Source,
                ItemCount = counts.TryGetValue(c.Code, out var n) ? n : 0,
            })
            .OrderBy(c => c.Code, StringComparer.Ordinal)
            .ToList();
    }

    public HprpLibraryCategoryEntry AddCategory(string code, string? displayName, string user)
    {
        var c = Category(code);
        if (c.Length == 0)
            throw new PdfGenerationBadRequestException("Category code is required.");
        return _store.AppendCategory(c, displayName, HprpTenantRegistryActions.Add, User(user));
    }

    public HprpLibraryCategoryEntry RemoveCategory(string code, string user)
    {
        var c = Category(code);
        if (c.Length == 0)
            throw new PdfGenerationBadRequestException("Category code is required.");
        return _store.AppendCategory(c, null, HprpTenantRegistryActions.Remove, User(user));
    }

    // ---- usage -----------------------------------------------------------------------------------------------

    public IReadOnlyList<HprpLibraryUsage> Usage(string kind, string id)
    {
        var k = Kind(kind);
        var itemId = ItemId(k, id);
        return UsageIndex().TryGetValue(k + "/" + itemId, out var list) ? list : [];
    }

    /// <summary>(kind/id) → template layers referencing it, over file packages and every active DB layer.</summary>
    public IReadOnlyDictionary<string, List<HprpLibraryUsage>> UsageIndex()
    {
        var index = new Dictionary<string, List<HprpLibraryUsage>>(StringComparer.OrdinalIgnoreCase);
        foreach (var layer in _templates.ListAllLayers())
        {
            var refs = HprpLibraryReferences.Collect(layer.Package.Layout, CanonicalHeaderId);
            foreach (var group in refs.GroupBy(r => r.Kind + "/" + r.Id, StringComparer.OrdinalIgnoreCase))
            {
                if (!index.TryGetValue(group.Key, out var list))
                    index[group.Key] = list = [];
                list.Add(new HprpLibraryUsage
                {
                    TemplateId = layer.Package.Manifest.Id,
                    Variant = layer.Variant,
                    DisplayName = layer.Package.Manifest.DisplayName,
                    Layer = layer.Layer,
                    TenantCode = layer.TenantCode.Length == 0 ? null : layer.TenantCode,
                    Revision = layer.Revision?.Revision,
                    ElementPaths = group.Select(r => r.ElementPath).ToList(),
                    Via = group.Select(r => r.Via).Distinct().ToList(),
                });
            }
        }

        return index;
    }

    // ---- helpers ---------------------------------------------------------------------------------------------

    private HprpLibraryRevision SetStatus(string kind, string id, string status, string action, string user, string? note)
    {
        var k = Kind(kind);
        var itemId = ItemId(k, id);
        var head = Head(k, itemId);
        if (head is null)
        {
            // A file seed is archived by importing it first so the hide is recorded in the DB.
            var file = ReadFileContent(k, itemId) ?? throw new KeyNotFoundException($"Library {k}/{itemId} not found.");
            if (status == HprpLibraryStatuses.Active)
                throw new PdfGenerationBadRequestException($"Library {k}/{itemId} is not archived.");
            var displayName = DisplayNameOf(file) ?? itemId;
            head = _store.Append(new HprpNewLibraryRevision
            {
                Kind = k,
                ItemId = itemId,
                Action = HprpLibraryActions.Import,
                DisplayName = displayName,
                Category = DefaultCategory(k),
                Content = Normalize(k, itemId, file, displayName),
                Sample = SampleText(ReadSeedSample(k, itemId)),
                ChangeSummary = "imported from file seed " + RelativeSource(FileSourcePath(k, itemId)),
                CreatedBy = User(user),
            });
        }

        if (head.Status == status)
            throw new PdfGenerationBadRequestException($"Library {k}/{itemId} is already {status}.");

        var usage = Usage(k, itemId).Count;
        var revision = _store.Append(new HprpNewLibraryRevision
        {
            Kind = k,
            ItemId = itemId,
            Action = action,
            Status = status,
            DisplayName = head.DisplayName,
            Category = head.Category,
            Content = head.Content!,
            Sample = head.Sample,
            SourceRevision = head.Revision,
            ChangeSummary = status == HprpLibraryStatuses.Archived
                ? $"archived (hidden from pickers; {usage} template layer(s) still reference it and keep rendering)"
                : "restored",
            Note = note,
            CreatedBy = User(user),
        });
        _overlay.Invalidate();
        return revision;
    }

    private HprpLibraryRevision? Head(string kind, string itemId) =>
        _overlay.Heads(kind).FirstOrDefault(h => string.Equals(h.ItemId, itemId, StringComparison.OrdinalIgnoreCase));

    private HprpLibraryListItem FromHead(HprpLibraryRevision head, IReadOnlyDictionary<string, List<HprpLibraryUsage>> usage)
    {
        IReadOnlyList<string> tags = [];
        int? elementCount = null;
        if (head.Content is not null)
        {
            var content = Parse(head.Content);
            if (content.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array)
                tags = t.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
            if (head.Kind == HprpLibraryKinds.Fragments
                && content.TryGetProperty("elements", out var e) && e.ValueKind == JsonValueKind.Array)
                elementCount = e.GetArrayLength();
        }

        return new HprpLibraryListItem
        {
            Kind = head.Kind,
            Id = head.ItemId,
            DisplayName = head.DisplayName.Length == 0 ? head.ItemId : head.DisplayName,
            Category = head.Category,
            Tags = tags,
            Layer = DbLayer,
            Status = head.Status,
            Revision = head.Revision,
            RevisionId = head.Id,
            LastEditor = head.CreatedBy,
            LastEditedAt = head.CreatedAt,
            LastSummary = head.ChangeSummary,
            HasSample = head.Sample is not null,
            FileSource = RelativeSource(FileSourcePath(head.Kind, head.ItemId)),
            UsageCount = UsageCount(usage, head.Kind, head.ItemId),
            ElementCount = elementCount,
        };
    }

    private static int UsageCount(IReadOnlyDictionary<string, List<HprpLibraryUsage>> usage, string kind, string id) =>
        usage.TryGetValue(kind + "/" + id, out var list) ? list.Count : 0;

    private sealed record FileItem(string Id, string DisplayName, IReadOnlyList<string> Tags, int? ElementCount);

    private IEnumerable<FileItem> FileItems(string kind) => kind switch
    {
        HprpLibraryKinds.Tables => _tables.ListFiles().Select(p => new FileItem(p.Id, Name(p.DisplayName, p.Id), p.Tags, null)),
        HprpLibraryKinds.Headers => _headers.ListFiles().Select(p => new FileItem(p.Id, Name(p.DisplayName, p.Id), p.Tags, null)),
        HprpLibraryKinds.Fragments => _fragments.ListFiles().Select(p => new FileItem(p.Id, Name(p.DisplayName, p.Id), p.Tags, p.Elements.Count)),
        _ => [],
    };

    private static string Name(string? displayName, string id) => string.IsNullOrWhiteSpace(displayName) ? id : displayName;

    private string? FileSourcePath(string kind, string id) => kind switch
    {
        HprpLibraryKinds.Tables => _tables.FileSourcePath(id),
        HprpLibraryKinds.Headers => _headers.FileSourcePath(id),
        HprpLibraryKinds.Fragments => _fragments.FileSourcePath(id),
        _ => null,
    };

    /// <summary>Raw JSON of the file seed (keeps properties the C# model does not know).</summary>
    private JsonElement? ReadFileContent(string kind, string id)
    {
        var path = FileSourcePath(kind, id);
        if (path is null)
            return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    private JsonElement? ReadSeedSample(string kind, string id)
    {
        var path = Path.Combine(_templatesRoot, SeedSamplesFolder, kind, id + ".json");
        if (!File.Exists(path))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    private string? RelativeSource(string? path)
    {
        if (path is null)
            return null;
        var full = Path.GetFullPath(path);
        var repo = HprpTemplatePaths.FindRepoRoot(_templatesRoot);
        return repo is not null && full.StartsWith(repo, StringComparison.OrdinalIgnoreCase)
            ? Path.GetRelativePath(repo, full).Replace('\\', '/')
            : Path.GetFileName(full);
    }

    private static string DefaultCategory(string kind) => kind switch
    {
        HprpLibraryKinds.Tables => "table",
        HprpLibraryKinds.Headers => "header",
        _ => "",
    };

    private static string SafeCategoryOrEmpty(string? category)
    {
        try
        {
            return Category(category);
        }
        catch (PdfGenerationBadRequestException)
        {
            return "";
        }
    }

    /// <summary>
    /// Validates <paramref name="content"/> as a preset of <paramref name="kind"/>, forces <c>id</c> /
    /// <c>displayName</c> and returns the compact JSON that is stored (unknown properties are kept).
    /// </summary>
    public static string Normalize(string kind, string itemId, JsonElement content, string? displayName)
    {
        if (content.ValueKind != JsonValueKind.Object)
            throw new PdfGenerationBadRequestException("Library content must be a JSON object.");

        var node = JsonNode.Parse(content.GetRawText())!.AsObject();
        node["id"] = itemId;
        if (!string.IsNullOrWhiteSpace(displayName))
            node["displayName"] = displayName;
        node.Remove("category");
        var json = node.ToJsonString(StoreJson);

        var errors = new List<string>();
        try
        {
            switch (kind)
            {
                case HprpLibraryKinds.Tables:
                    var table = JsonSerializer.Deserialize<HprpTablePreset>(json, HprpJson.Options)!;
                    if (table.Columns.Count == 0)
                        errors.Add("table preset needs at least one column.");
                    for (var i = 0; i < table.Columns.Count; i++)
                    {
                        if (string.IsNullOrWhiteSpace(table.Columns[i].Id))
                            errors.Add($"columns[{i}].id is required.");
                    }

                    if (!HprpTableRowModes.All.Contains(table.RowMode))
                        errors.Add($"rowMode '{table.RowMode}' is not supported.");
                    break;
                case HprpLibraryKinds.Headers:
                    var header = JsonSerializer.Deserialize<HprpHeaderPreset>(json, HprpJson.Options)!;
                    if (header.Columns.Count == 0)
                        errors.Add("header preset needs at least one column.");
                    foreach (var column in header.Columns)
                    {
                        if (!HprpHeaderColumnKinds.All.Contains(column.Kind))
                            errors.Add($"header column kind '{column.Kind}' is not supported.");
                    }

                    break;
                case HprpLibraryKinds.Fragments:
                    var fragment = JsonSerializer.Deserialize<HprpFragmentPreset>(json, HprpJson.Options)!;
                    errors.AddRange(HprpFragmentValidator.Validate(fragment));
                    break;
            }
        }
        catch (JsonException ex)
        {
            errors.Add("content does not match the " + kind + " shape: " + ex.Message);
        }

        if (errors.Count > 0)
            throw new PdfGenerationBadRequestException($"Invalid library {kind}/{itemId}: " + string.Join(" ", errors));
        return json;
    }

    /// <summary>Minimal valid item of each kind for "new blank item".</summary>
    public static JsonElement Blank(string kind, string id, string displayName)
    {
        JsonObject node = kind switch
        {
            HprpLibraryKinds.Tables => new JsonObject
            {
                ["id"] = id,
                ["displayName"] = displayName,
                ["tags"] = new JsonArray(),
                ["rowMode"] = HprpTableRowModes.Freedom,
                ["freedomRowCount"] = 5,
                ["columns"] = new JsonArray(
                    new JsonObject { ["id"] = "col1", ["title"] = "หัวข้อ", ["weight"] = 1 },
                    new JsonObject { ["id"] = "col2", ["title"] = "รายละเอียด", ["weight"] = 2 }),
                ["chrome"] = new JsonObject { ["border"] = "thin", ["headerFill"] = "$branding.sectionHeaderBackground" },
            },
            HprpLibraryKinds.Headers => new JsonObject
            {
                ["id"] = id,
                ["displayName"] = displayName,
                ["tags"] = new JsonArray(),
                ["titleRowHeightMm"] = 21.6,
                ["bottomRowHeightMm"] = 0,
                ["bottomMode"] = HprpHeaderBottomModes.None,
                ["columns"] = new JsonArray(
                    new JsonObject { ["id"] = "logo", ["kind"] = HprpHeaderColumnKinds.Logo, ["widthMm"] = 40, ["bind"] = "$.header.logoBase64" },
                    new JsonObject { ["id"] = "title", ["kind"] = HprpHeaderColumnKinds.Title, ["weight"] = 2, ["bind"] = "$.title" }),
                ["chrome"] = new JsonObject { ["border"] = "thin" },
            },
            _ => new JsonObject
            {
                ["id"] = id,
                ["displayName"] = displayName,
                ["tags"] = new JsonArray(),
                ["elements"] = new JsonArray(new JsonObject
                {
                    ["id"] = "text",
                    ["type"] = HprpDesignerElementTypes.BoxText,
                    ["band"] = "content",
                    ["place"] = "below",
                    ["box"] = new JsonObject { ["xMm"] = 0, ["yMm"] = 0, ["wMm"] = 206, ["hMm"] = 8 },
                    ["text"] = "ข้อความ",
                    ["chrome"] = new JsonObject { ["border"] = "thin" },
                }),
            },
        };
        return JsonSerializer.SerializeToElement(node);
    }

    private static string? DisplayNameOf(JsonElement content) =>
        content.ValueKind == JsonValueKind.Object
        && content.TryGetProperty("displayName", out var d)
        && d.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(d.GetString())
            ? d.GetString()
            : null;

    private static string? SampleText(JsonElement? sample)
    {
        if (sample is not { } s || s.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return null;
        if (s.ValueKind != JsonValueKind.Object)
            throw new PdfGenerationBadRequestException("Library sample must be a JSON object.");
        return JsonNode.Parse(s.GetRawText())!.ToJsonString(StoreJson);
    }

    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    /// <summary>Top-level keys that changed (and element ids for fragments).</summary>
    public static string Describe(JsonElement? before, JsonElement after)
    {
        if (before is null)
            return "created";
        var a = JsonNode.Parse(before.Value.GetRawText())!.AsObject();
        var b = JsonNode.Parse(after.GetRawText())!.AsObject();
        var changed = a.Select(p => p.Key).Union(b.Select(p => p.Key))
            .Where(k => k != "elements" && !JsonNode.DeepEquals(a[k], b[k]))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();
        var parts = new List<string>();
        if (changed.Count > 0)
            parts.Add("changed " + string.Join(", ", changed.Take(8)) + (changed.Count > 8 ? $" (+{changed.Count - 8})" : ""));
        if (!JsonNode.DeepEquals(a["elements"], b["elements"]))
            parts.Add("elements changed");
        return parts.Count == 0 ? "no content changes" : string.Join("; ", parts);
    }

    private static string User(string? user)
    {
        var value = string.IsNullOrWhiteSpace(user) ? "unknown" : user.Trim();
        return value.Length > 256 ? value[..256] : value;
    }
}
