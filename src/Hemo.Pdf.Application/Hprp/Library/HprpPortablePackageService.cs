using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hemo.Pdf.Application.Hprp.Store;
using Hemo.Pdf.Application.Hprp.Studio;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Library;

namespace Hemo.Pdf.Application.Hprp.Library;

public sealed class HprpExportResult
{
    public required byte[] Bytes { get; init; }
    public required string FileName { get; init; }
    public required string TemplateId { get; init; }
    public required string Variant { get; init; }
    public required string Layer { get; init; }

    /// <summary>Tenant whose override was exported (empty for global/file).</summary>
    public string TenantCode { get; init; } = "";
    public string? Version { get; init; }
    public int EngineVersion { get; init; }
    public IReadOnlyList<string> Embedded { get; init; } = [];
    public IReadOnlyList<string> Missing { get; init; } = [];
}

public static class HprpImportResolutions
{
    /// <summary>Keep the library item and add the embedded one under a suffixed id; the template is rewritten to it.</summary>
    public const string KeepBoth = "keep-both";

    /// <summary>Ignore the embedded copy; the template renders with the library's version.</summary>
    public const string UseLibrary = "use-library";

    /// <summary>Append the embedded content as a new revision of the library item (affects every template using it).</summary>
    public const string Overwrite = "overwrite";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { KeepBoth, UseLibrary, Overwrite };
}

public static class HprpImportItemStatuses
{
    public const string New = "new";
    public const string Same = "same";
    public const string Conflict = "conflict";
}

public sealed class HprpImportItemPlan
{
    public required string Kind { get; init; }
    public required string Id { get; init; }
    public string? DisplayName { get; init; }
    public required string Status { get; init; }
    public string? LibraryLayer { get; init; }
    public int? LibraryRevision { get; init; }
    public int? EmbeddedRevision { get; init; }
    public string? EmbeddedSha256 { get; init; }
    public string? LibrarySha256 { get; init; }

    /// <summary>Id used by keep-both.</summary>
    public string? KeepBothId { get; init; }

    public int UsageCount { get; init; }
}

public sealed class HprpImportPlan
{
    public required string TemplateId { get; init; }
    public required string Variant { get; init; }
    public required string DisplayName { get; init; }
    public string? Version { get; init; }
    public int EngineVersion { get; init; }
    public string? LayoutMode { get; init; }
    public bool TemplateExists { get; init; }
    public bool HasSample { get; init; }
    public IReadOnlyList<HprpImportItemPlan> Items { get; init; } = [];
    public IReadOnlyList<string> Missing { get; init; } = [];
    public IReadOnlyList<string> Errors { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public bool HasConflicts => Items.Any(i => i.Status == HprpImportItemStatuses.Conflict);
}

public sealed class HprpImportRequest
{
    public string? Scope { get; set; }
    public string? TenantCode { get; set; }

    /// <summary>Import under another template id (copy). Default: the manifest id.</summary>
    public string? TargetTemplateId { get; set; }

    /// <summary>Applied to every conflict without an explicit entry in <see cref="Resolutions"/>. Null = ask (409).</summary>
    public string? DefaultResolution { get; set; }

    /// <summary>"kind/id" → keep-both | use-library | overwrite.</summary>
    public Dictionary<string, string> Resolutions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Import even when a referenced preset is neither embedded nor in the library.</summary>
    public bool AllowMissing { get; set; }

    public string? Note { get; set; }
}

public sealed class HprpImportLibraryAction
{
    public required string Kind { get; init; }
    public required string Id { get; init; }
    public required string Action { get; init; }
    public string? NewId { get; init; }
    public int? Revision { get; init; }
}

public sealed class HprpImportResult
{
    public required string TemplateId { get; init; }
    public required string Variant { get; init; }
    public required HprpTemplateRevision Revision { get; init; }
    public bool CreatedTemplate { get; init; }
    public bool StartsDisabled { get; init; }
    public IReadOnlyList<HprpImportLibraryAction> Library { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed class HprpImportConflictException(HprpImportPlan plan, string message) : Exception(message)
{
    public HprpImportPlan Plan { get; } = plan;
}

public sealed class HprpSeedExportResult
{
    public required byte[] Bytes { get; init; }
    public required string FileName { get; init; }

    /// <summary>Repo-relative paths written into the zip.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];
}

/// <summary>
/// Portable <c>.hprp</c> (embedded library + sample) export/import and repo seed export (HEM-1074 Phase 4).
/// Nothing here writes into the repo: exports are returned as bytes for download.
/// </summary>
public sealed class HprpPortablePackageService
{
    public const string SeedRoot = "assets/templates";

    private static readonly JsonSerializerOptions FileJson = new(HprpJson.Options)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly LayeredHprpTemplateStore _layers;
    private readonly HprpTemplateEditService _edits;
    private readonly HprpLibraryService _library;
    private readonly HprpPackService _pack;
    private readonly HprpTemplateEnablementService? _enablement;
    private readonly IHprpTemplateRevisionStore _revisions;

    public HprpPortablePackageService(
        LayeredHprpTemplateStore layers,
        IHprpTemplateRevisionStore revisions,
        HprpTemplateEditService edits,
        HprpLibraryService library,
        HprpPackService pack,
        HprpTemplateEnablementService? enablement = null)
    {
        _layers = layers;
        _revisions = revisions;
        _edits = edits;
        _library = library;
        _pack = pack;
        _enablement = enablement;
    }

    // ---- .hprp export ----------------------------------------------------------------------------------------

    /// <summary>
    /// Exports what renders for (template, variant[, tenant]) as a portable .hprp: referenced library items are
    /// embedded under <c>library/</c> and the sample as <c>sample.json</c>. Embedding raises
    /// <c>manifest.engineVersion</c> to <see cref="HprpEngine.EmbeddedLibraryVersion"/>.
    /// </summary>
    public async Task<HprpExportResult> ExportAsync(
        string templateId,
        string? variant,
        string? tenantCode,
        bool embedLibrary = true,
        long? revisionId = null,
        CancellationToken cancellationToken = default)
    {
        var (package, layer, normalizedVariant, sample, exportedTenant) = Source(templateId, variant, tenantCode, revisionId);
        return await BuildExportAsync(package, layer, normalizedVariant, sample, exportedTenant, embedLibrary, cancellationToken);
    }

    /// <summary>Layer reported for an editor draft export (not read from a stored layer).</summary>
    public const string DraftLayer = "draft";

    /// <summary>
    /// Phase 4.5 (S14): the editor's unsaved draft goes through the same packer as <see cref="ExportAsync"/>
    /// (library items embedded, sample included) instead of a browser-side zip of manifest/layout/labels only.
    /// </summary>
    public Task<HprpExportResult> ExportDraftAsync(
        HprpPackage draft,
        JsonElement? sample,
        string? tenantCode,
        bool embedLibrary = true,
        CancellationToken cancellationToken = default)
    {
        var normalizedVariant = HprpTemplatePaths.NormalizeVariant(draft.Manifest.Variant);
        var effectiveSample = sample is { ValueKind: JsonValueKind.Object or JsonValueKind.Array } given
            ? given
            : HprpStudioSamplePayloads.TryLoad(_pack.TemplatesRoot, draft.Manifest.Id, normalizedVariant)
                ?? _layers.TryGetSample(tenantCode, draft.Manifest.Id, normalizedVariant);
        return BuildExportAsync(draft, DraftLayer, normalizedVariant, effectiveSample, tenantCode?.Trim() ?? "", embedLibrary, cancellationToken);
    }

    private async Task<HprpExportResult> BuildExportAsync(
        HprpPackage package,
        string layer,
        string normalizedVariant,
        JsonElement? sample,
        string exportedTenant,
        bool embedLibrary,
        CancellationToken cancellationToken)
    {
        var embedded = new List<HprpEmbeddedLibraryItem>();
        var missing = new List<string>();
        if (embedLibrary)
        {
            foreach (var (kind, id) in HprpLibraryReferences.Distinct(
                         HprpLibraryReferences.Collect(package.Layout, _library.CanonicalHeaderId)))
            {
                var resolved = _library.Resolve(kind, id);
                if (resolved is null)
                {
                    missing.Add($"{kind}/{id}");
                    continue;
                }

                var content = resolved.Value.Content;
                embedded.Add(new HprpEmbeddedLibraryItem
                {
                    Kind = kind,
                    Id = id,
                    DisplayName = resolved.Value.Head?.DisplayName is { Length: > 0 } dn ? dn : DisplayNameOf(content),
                    Category = resolved.Value.Head?.Category is { Length: > 0 } c ? c : null,
                    Revision = resolved.Value.Head?.Revision,
                    ContentSha256 = HprpLibraryContent.Hash(content),
                    Content = content,
                });
            }
        }

        var manifest = embedded.Count > 0 && package.Manifest.EngineVersion < HprpEngine.EmbeddedLibraryVersion
            ? CopyManifest(package.Manifest, m => m["engineVersion"] = HprpEngine.EmbeddedLibraryVersion)
            : package.Manifest;
        var portable = new HprpPackage
        {
            Manifest = manifest,
            Layout = package.Layout,
            LabelsByLanguage = package.LabelsByLanguage,
            SourcePath = package.SourcePath,
            EmbeddedLibrary = embedded,
            Sample = sample,
        };

        using var stream = new MemoryStream();
        await HprpPackageReader.WriteZipAsync(portable, stream, cancellationToken);
        var hasVariants = !HprpTemplatePaths.IsDefaultVariant(normalizedVariant)
            || _layers.Files.ListCachedPackages().Count(p =>
                string.Equals(p.Manifest.Id, package.Manifest.Id, StringComparison.OrdinalIgnoreCase)) > 1;
        return new HprpExportResult
        {
            Bytes = stream.ToArray(),
            FileName = ExportFileName(package.Manifest.Id, normalizedVariant, hasVariants, exportedTenant),
            TemplateId = package.Manifest.Id,
            Variant = normalizedVariant,
            Layer = layer,
            TenantCode = exportedTenant,
            Version = manifest.Version,
            EngineVersion = manifest.EngineVersion,
            Embedded = embedded.Select(e => $"{e.Kind}/{e.Id}").ToList(),
            Missing = missing,
        };
    }

    // ---- .hprp import ----------------------------------------------------------------------------------------

    public HprpPackage Read(Stream zip, string sourceName)
    {
        try
        {
            return HprpPackageReader.ReadZip(zip, "upload:" + sourceName);
        }
        catch (HprpPackageLimitException ex)
        {
            throw new PdfGenerationBadRequestException($"นำเข้าไม่ได้: {ex.MessageTh} ({ex.Message})");
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or JsonException)
        {
            throw new PdfGenerationBadRequestException("Not a valid .hprp: " + ex.Message);
        }
    }

    public HprpImportPlan Plan(HprpPackage package, string? targetTemplateId = null)
    {
        var usage = _library.UsageIndex();
        var items = new List<HprpImportItemPlan>();
        foreach (var item in package.EmbeddedLibrary)
        {
            var resolved = _library.Resolve(item.Kind, item.Id);
            string status;
            if (resolved is null)
                status = HprpImportItemStatuses.New;
            else if (HprpLibraryContent.SameContent(WithoutVolatile(resolved.Value.Content), WithoutVolatile(item.Content)))
                status = HprpImportItemStatuses.Same;
            else
                status = HprpImportItemStatuses.Conflict;

            items.Add(new HprpImportItemPlan
            {
                Kind = item.Kind,
                Id = item.Id,
                DisplayName = item.DisplayName ?? DisplayNameOf(item.Content),
                Status = status,
                LibraryLayer = resolved is null ? null : resolved.Value.Head is null ? HprpLibraryService.FileLayer : HprpLibraryService.DbLayer,
                LibraryRevision = resolved?.Head?.Revision,
                EmbeddedRevision = item.Revision,
                EmbeddedSha256 = HprpLibraryContent.Hash(item.Content),
                LibrarySha256 = resolved is null ? null : HprpLibraryContent.Hash(resolved.Value.Content),
                KeepBothId = status == HprpImportItemStatuses.Conflict ? FreeId(item.Kind, item.Id) : null,
                UsageCount = usage.TryGetValue(item.Kind + "/" + item.Id, out var u) ? u.Count : 0,
            });
        }

        var templateId = string.IsNullOrWhiteSpace(targetTemplateId) ? package.Manifest.Id : targetTemplateId.Trim();
        var report = HprpReferenceValidator.Validate(package, new HprpReferenceContext
        {
            LibraryHas = _library.Exists,
            CanonicalHeaderId = _library.CanonicalHeaderId,
            Sample = package.Sample,
        });
        return new HprpImportPlan
        {
            TemplateId = templateId,
            Variant = HprpTemplatePaths.NormalizeVariant(package.Manifest.Variant),
            DisplayName = package.Manifest.DisplayName,
            Version = package.Manifest.Version,
            EngineVersion = package.Manifest.EngineVersion,
            LayoutMode = package.Manifest.LayoutMode,
            TemplateExists = _layers.TemplateIdExists(templateId),
            HasSample = package.Sample is not null,
            Items = items,
            Missing = report.MissingLibraryItems.Select(m => $"{m.Kind}/{m.Id}").ToList(),
            Errors = _pack.Validate(package).Errors
                .Concat(report.Errors.Where(e => !e.Contains("is not in the library and not embedded", StringComparison.Ordinal)))
                .Distinct(StringComparer.Ordinal)
                .ToList(),
            Warnings = report.Warnings,
        };
    }

    public HprpImportResult Import(HprpPackage package, HprpImportRequest request, string user, string sourceName)
    {
        if (request.DefaultResolution is { } d && !HprpImportResolutions.All.Contains(d))
            throw new PdfGenerationBadRequestException($"Unknown resolution '{d}' (keep-both | use-library | overwrite).");
        foreach (var (key, value) in request.Resolutions)
        {
            if (!HprpImportResolutions.All.Contains(value))
                throw new PdfGenerationBadRequestException($"Unknown resolution '{value}' for {key}.");
        }

        var plan = Plan(package, request.TargetTemplateId);
        if (plan.Errors.Count > 0)
            throw new PdfGenerationBadRequestException("The package has reference errors: " + string.Join(" ", plan.Errors));

        var unresolved = plan.Items
            .Where(i => i.Status == HprpImportItemStatuses.Conflict)
            .Where(i => ResolutionFor(request, i) is null)
            .ToList();
        if (unresolved.Count > 0)
        {
            throw new HprpImportConflictException(plan,
                "Library conflicts need a choice: " + string.Join(", ", unresolved.Select(i => i.Kind + "/" + i.Id)));
        }

        if (plan.Missing.Count > 0 && !request.AllowMissing)
        {
            throw new PdfGenerationBadRequestException(
                "Referenced presets are neither embedded nor in the library: " + string.Join(", ", plan.Missing)
                + ". Re-export with embedding, import them first, or set allowMissing.");
        }

        var layerKey = HprpTemplateEditService.CreateKey(plan.TemplateId, package.Manifest.Variant, request.Scope, request.TenantCode);
        var existed = _layers.TemplateIdExists(layerKey.TemplateId);
        var actions = new List<HprpImportLibraryAction>();
        var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var itemPlan in plan.Items)
        {
            var item = package.EmbeddedLibrary.First(e => e.Kind == itemPlan.Kind
                && string.Equals(e.Id, itemPlan.Id, StringComparison.OrdinalIgnoreCase));
            switch (itemPlan.Status)
            {
                case HprpImportItemStatuses.New:
                    var created = _library.ImportEmbedded(item, item.Id, user, sourceName);
                    actions.Add(new() { Kind = item.Kind, Id = item.Id, Action = "added", Revision = created.Revision });
                    break;
                case HprpImportItemStatuses.Same:
                    actions.Add(new() { Kind = item.Kind, Id = item.Id, Action = "same" });
                    break;
                default:
                    var resolution = ResolutionFor(request, itemPlan)!;
                    if (resolution == HprpImportResolutions.UseLibrary)
                    {
                        actions.Add(new() { Kind = item.Kind, Id = item.Id, Action = HprpImportResolutions.UseLibrary });
                    }
                    else if (resolution == HprpImportResolutions.Overwrite)
                    {
                        var saved = _library.Save(item.Kind, item.Id, new HprpLibrarySaveRequest
                        {
                            Content = item.Content,
                            Note = $"overwritten by import of {sourceName}",
                        }, user);
                        actions.Add(new() { Kind = item.Kind, Id = item.Id, Action = HprpImportResolutions.Overwrite, Revision = saved.Revision });
                    }
                    else
                    {
                        var newId = FreeId(item.Kind, item.Id);
                        var added = _library.ImportEmbedded(item, newId, user, sourceName);
                        renames[item.Kind + "/" + item.Id] = newId;
                        actions.Add(new() { Kind = item.Kind, Id = item.Id, Action = HprpImportResolutions.KeepBoth, NewId = newId, Revision = added.Revision });
                    }

                    break;
            }
        }

        var toSave = RewriteForImport(package, layerKey.TemplateId, renames);
        var revision = _edits.Save(layerKey, toSave, user,
            request.Note ?? $"imported from {sourceName}" + (renames.Count > 0 ? " (library ids renamed: " + string.Join(", ", renames.Select(r => r.Key + "→" + r.Value)) + ")" : ""),
            package.Sample);

        var startsDisabled = false;
        if (!existed && _enablement is not null)
        {
            _enablement.Set(layerKey.TemplateId, null, false, user, "imported template starts disabled");
            startsDisabled = true;
        }

        return new HprpImportResult
        {
            TemplateId = layerKey.TemplateId,
            Variant = layerKey.Variant,
            Revision = revision,
            CreatedTemplate = !existed,
            StartsDisabled = startsDisabled,
            Library = actions,
            Warnings = plan.Warnings,
        };
    }

    // ---- seed export -----------------------------------------------------------------------------------------

    /// <summary>
    /// Template revision → repo folder layout (<c>assets/templates/reports/{id}/…</c>) as a zip, plus the DB library
    /// items it references that differ from (or are missing in) the file seeds. Global layer / file only:
    /// tenant overrides have no file representation.
    /// </summary>
    public HprpSeedExportResult ExportTemplateSeed(string templateId, string? variant, long? revisionId = null, bool includeLibrary = true)
    {
        var (package, layer, normalizedVariant, sample, _) = Source(templateId, variant, null, revisionId, forSeed: true);
        var id = package.Manifest.Id;
        var variantBased = !HprpTemplatePaths.IsDefaultVariant(normalizedVariant)
            || _layers.Files.ListCachedPackages().Any(p =>
                string.Equals(p.Manifest.Id, id, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(p.Manifest.Variant));
        var reportDir = $"{SeedRoot}/reports/{id}";
        var dir = variantBased ? $"{reportDir}/variants/{normalizedVariant}" : reportDir;

        var files = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            [$"{dir}/{HprpPackageReader.ManifestFileName}"] = ToFileJson(package.Manifest),
            [$"{dir}/{HprpPackageReader.LayoutFileName}"] = LayoutFileJson(package.Layout),
        };
        foreach (var (language, labels) in package.LabelsByLanguage.OrderBy(l => l.Key, StringComparer.Ordinal))
            files[$"{dir}/labels.{language}.json"] = ToFileJson(new SortedDictionary<string, string>(labels.ToDictionary(k => k.Key, k => k.Value), StringComparer.Ordinal));
        if (sample is { } s && !variantBased)
            files[$"{reportDir}/{HprpPackageReader.SampleFileName}"] = ToFileJson(s);

        var notes = new List<string>();
        if (includeLibrary)
        {
            foreach (var (kind, itemId) in HprpLibraryReferences.Distinct(
                         HprpLibraryReferences.Collect(package.Layout, _library.CanonicalHeaderId)))
            {
                var resolved = _library.Resolve(kind, itemId);
                if (resolved?.Head is null)
                    continue; // file seed already in the repo (or missing)
                var detail = _library.Get(kind, itemId);
                if (detail?.Item.FileSource is not null)
                {
                    var onDisk = File.ReadAllText(Path.Combine(HprpTemplatePaths.FindRepoRoot(_pack.TemplatesRoot) ?? "", detail.Item.FileSource));
                    using var diskDoc = JsonDocument.Parse(onDisk, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                    if (HprpLibraryContent.SameContent(diskDoc.RootElement, resolved.Value.Content))
                        continue;
                }

                AddLibraryFiles(files, kind, itemId, resolved.Value.Content, resolved.Value.Head.Sample);
                notes.Add($"{kind}/{itemId} r{resolved.Value.Head.Revision}");
            }
        }

        var readme = new StringBuilder()
            .AppendLine("HEM-1074 seed export (not written into the repo automatically).")
            .AppendLine()
            .AppendLine($"Template: {id} variant {normalizedVariant}, source layer {layer}, version {package.Manifest.Version}.")
            .AppendLine("Unzip at the hemo-pdf repo root; paths are repo-relative:")
            .AppendLine($"  {dir}/manifest.json, layout.json, labels.*.json")
            .AppendLine(variantBased
                ? "  (variant folder: sample.json lives at the report folder and is shared, so it is not exported here)"
                : $"  {reportDir}/sample.json")
            .AppendLine("  assets/templates/presets/{tables|headers|fragments}/{id}.json  library items edited in the DB")
            .AppendLine("  assets/templates/presets/samples/{kind}/{id}.json              library item samples")
            .AppendLine(notes.Count == 0 ? "Library items: none differ from the repo seeds." : "Library items included: " + string.Join(", ", notes))
            .AppendLine("After committing, the DB layer can be reset so the file seed renders again.")
            .ToString().Replace("\r\n", "\n");
        files["SEED-README.txt"] = readme;
        return new HprpSeedExportResult
        {
            Bytes = Zip(files),
            FileName = $"seed-{id}{(variantBased ? "." + normalizedVariant : "")}-v{package.Manifest.Version}.zip",
            Files = files.Keys.ToList(),
        };
    }

    /// <summary>Library item (current head or one revision) → <c>assets/templates/presets/{kind}/{id}.json</c> zip.</summary>
    public HprpSeedExportResult ExportLibrarySeed(string kind, string id, long? revisionId = null)
    {
        var k = HprpLibraryService.Kind(kind);
        var itemId = HprpLibraryService.ItemId(k, id);
        JsonElement content;
        string? sample;
        string label;
        if (revisionId is { } rid)
        {
            var revision = _library.Revision(rid);
            if (revision is null || revision.Kind != k || !string.Equals(revision.ItemId, itemId, StringComparison.OrdinalIgnoreCase))
                throw new KeyNotFoundException($"Library revision {rid} of {k}/{itemId} not found.");
            content = JsonDocument.Parse(revision.Content!).RootElement.Clone();
            sample = revision.Sample;
            label = "r" + revision.Revision;
        }
        else
        {
            var detail = _library.Get(k, itemId) ?? throw new KeyNotFoundException($"Library {k}/{itemId} not found.");
            content = detail.Content;
            sample = detail.Sample is { } s ? s.GetRawText() : null;
            label = detail.Item.Revision is { } r ? "r" + r : "file";
        }

        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        AddLibraryFiles(files, k, itemId, content, sample);
        files["SEED-README.txt"] = $"HEM-1074 library seed export: {k}/{itemId} {label}.\nUnzip at the hemo-pdf repo root (paths are repo-relative).\nThe category is kept in the DB only (seed files have no category).\n";
        return new HprpSeedExportResult
        {
            Bytes = Zip(files),
            FileName = $"seed-library-{k}-{itemId}-{label}.zip",
            Files = files.Keys.ToList(),
        };
    }

    /// <summary>Reads a seed zip back as a folder template (for round-trip checks and offline review).</summary>
    public static HprpPackage ReadTemplateSeed(byte[] zip)
    {
        var temp = Path.Combine(Path.GetTempPath(), "hprp-seed-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
                archive.ExtractToDirectory(temp);
            var manifest = Directory.EnumerateFiles(Path.Combine(temp, "assets", "templates", "reports"), HprpPackageReader.ManifestFileName, SearchOption.AllDirectories).Single();
            var dir = Path.GetDirectoryName(manifest)!;
            var package = HprpPackageReader.ReadDirectory(dir);
            var samplePath = Path.Combine(dir, HprpPackageReader.SampleFileName);
            if (!File.Exists(samplePath))
                return package;
            using var doc = JsonDocument.Parse(File.ReadAllText(samplePath));
            return new HprpPackage
            {
                Manifest = package.Manifest,
                Layout = package.Layout,
                LabelsByLanguage = package.LabelsByLanguage,
                SourcePath = package.SourcePath,
                Sample = doc.RootElement.Clone(),
            };
        }
        finally
        {
            try
            {
                Directory.Delete(temp, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    // ---- helpers ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Phase 4.5 (M3): a tenant override export names the tenant (<c>{id}__tenant-{code}[.{variant}].hprp</c>) so it is
    /// not mistaken for the global template. The tenant goes before the variant segment because drop-in package
    /// files are parsed as <c>{id}.{variant}.hprp</c>; the manifest inside still carries the real id.
    /// </summary>
    public static string ExportFileName(string templateId, string variant, bool includeVariantSegment, string? tenantCode)
    {
        var id = string.IsNullOrWhiteSpace(tenantCode) ? templateId : $"{templateId.Trim()}__tenant-{tenantCode.Trim()}";
        return HprpTemplatePaths.PackageFileName(id, variant, includeVariantSegment);
    }

    private (HprpPackage Package, string Layer, string Variant, JsonElement? Sample, string TenantCode) Source(
        string templateId, string? variant, string? tenantCode, long? revisionId, bool forSeed = false)
    {
        if (revisionId is { } rid)
        {
            var revision = _revisions.GetById(rid) ?? throw new KeyNotFoundException($"Revision {rid} not found.");
            if (revision.Content is null)
                throw new PdfGenerationBadRequestException($"Revision {rid} is a reset (no content).");
            if (!string.Equals(revision.TemplateId, ClinicalReportCatalogId(templateId), StringComparison.OrdinalIgnoreCase))
                throw new PdfGenerationBadRequestException($"Revision {rid} belongs to {revision.TemplateId}.");
            if (forSeed && revision.Key.IsTenantOverride)
                throw new PdfGenerationBadRequestException("Seed export is for the global layer; tenant overrides have no file representation.");
            var package = HprpPackageJson.Deserialize(revision.Content, LayeredHprpTemplateStore.SourcePath(revision));
            return (package, revision.Scope, revision.Variant, HprpPackageJson.ReadSample(revision.Content)
                ?? HprpStudioSamplePayloads.TryLoad(_pack.TemplatesRoot, revision.TemplateId, revision.Variant),
                revision.Key.TenantCode ?? "");
        }

        var resolved = _layers.Resolve(tenantCode, templateId, variant, includeTenant: !string.IsNullOrWhiteSpace(tenantCode))
            ?? throw new KeyNotFoundException($"Template '{templateId}' not found.");
        var sample = HprpPackageJson.ReadSample(resolved.Revision?.Content)
            ?? HprpStudioSamplePayloads.TryLoad(_pack.TemplatesRoot, resolved.Package.Manifest.Id, resolved.Variant);
        return (resolved.Package, resolved.Layer, resolved.Variant, sample,
            resolved.Layer == HprpLayerScopes.Tenant ? resolved.TenantCode : "");
    }

    private static string ClinicalReportCatalogId(string templateId) =>
        Hemo.Pdf.Core.Constants.ClinicalReportCatalog.ResolveEngineTemplateId((templateId ?? "").Trim());

    private string FreeId(string kind, string id)
    {
        for (var n = 1; n < 1000; n++)
        {
            var candidate = $"{id}-imported{(n == 1 ? "" : "-" + n)}";
            if (candidate.Length <= 128 && !_library.Exists(kind, candidate))
                return candidate;
        }

        throw new PdfGenerationBadRequestException($"No free id for {kind}/{id}.");
    }

    private static string? ResolutionFor(HprpImportRequest request, HprpImportItemPlan item) =>
        request.Resolutions.TryGetValue(item.Kind + "/" + item.Id, out var r) ? r : request.DefaultResolution;

    /// <summary>id / displayName differences alone are not a conflict.</summary>
    private static JsonElement WithoutVolatile(JsonElement content)
    {
        var node = JsonNode.Parse(content.GetRawText())!.AsObject();
        node.Remove("displayName");
        node.Remove("id");
        node.Remove("category");
        return JsonSerializer.SerializeToElement(node);
    }

    /// <summary>Manifest id → target id; presetId / preset / libraryRef ids renamed for keep-both.</summary>
    private static HprpPackage RewriteForImport(HprpPackage package, string templateId, IReadOnlyDictionary<string, string> renames)
    {
        var node = JsonSerializer.SerializeToNode(HprpStudioPackageDto.FromPackage(package), HprpJson.Options)!.AsObject();
        node["manifest"]!.AsObject()["id"] = templateId;
        if (renames.Count > 0 && node["layout"]?["elements"] is JsonArray elements)
            RenameRefs(elements, renames);
        var dto = node.Deserialize<HprpStudioPackageDto>(HprpJson.Options)!;
        return dto.ToPackage(package.SourcePath);
    }

    private static void RenameRefs(JsonArray elements, IReadOnlyDictionary<string, string> renames)
    {
        foreach (var element in elements.OfType<JsonObject>())
        {
            var type = element["type"]?.GetValue<string>();
            if (type == "config-table" && element["presetId"]?.GetValue<string>() is { } table
                && renames.TryGetValue(HprpLibraryKinds.Tables + "/" + table, out var newTable))
                element["presetId"] = newTable;
            if (type == "header" && element["preset"]?.GetValue<string>() is { } header
                && renames.TryGetValue(HprpLibraryKinds.Headers + "/" + header, out var newHeader))
                element["preset"] = newHeader;
            if (element["libraryRef"] is JsonObject libraryRef
                && libraryRef["kind"]?.GetValue<string>() is { } kind
                && libraryRef["id"]?.GetValue<string>() is { } refId
                && HprpLibraryKinds.Normalize(kind) is { } k
                && renames.TryGetValue(k + "/" + refId, out var newRef))
                libraryRef["id"] = newRef;
            if (element["children"] is JsonArray children)
                RenameRefs(children, renames);
        }
    }

    private static HprpManifest CopyManifest(HprpManifest manifest, Action<JsonObject> change)
    {
        var node = JsonSerializer.SerializeToNode(manifest, HprpJson.Options)!.AsObject();
        change(node);
        return node.Deserialize<HprpManifest>(HprpJson.Options)!;
    }

    private static string? DisplayNameOf(JsonElement content) =>
        content.ValueKind == JsonValueKind.Object && content.TryGetProperty("displayName", out var d) && d.ValueKind == JsonValueKind.String
            ? d.GetString()
            : null;

    private static void AddLibraryFiles(SortedDictionary<string, string> files, string kind, string id, JsonElement content, string? sample)
    {
        files[$"{SeedRoot}/presets/{kind}/{id}.json"] = ToFileJson(content);
        if (sample is not null)
        {
            using var doc = JsonDocument.Parse(sample);
            files[$"{SeedRoot}/{HprpLibraryService.SeedSamplesFolder}/{kind}/{id}.json"] = ToFileJson(doc.RootElement);
        }
    }

    /// <summary>Repo file formatting: 2-space indent, readable Thai, LF, trailing newline.</summary>
    public static string ToFileJson<T>(T value) =>
        JsonSerializer.Serialize(value, FileJson).Replace("\r\n", "\n") + "\n";

    private static string LayoutFileJson(HprpLayout layout)
    {
        var node = JsonSerializer.SerializeToNode(layout, FileJson)!.AsObject();
        foreach (var key in node.Where(p => p.Value is JsonArray { Count: 0 }).Select(p => p.Key).ToList())
            node.Remove(key);
        return ToFileJson(node);
    }

    private static byte[] Zip(SortedDictionary<string, string> files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, text) in files)
            {
                var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
        }

        return stream.ToArray();
    }
}
