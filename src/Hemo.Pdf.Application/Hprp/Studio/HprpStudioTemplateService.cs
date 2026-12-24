using System.Text.Json;
using System.Text.Json.Nodes;
using Hemo.Pdf.Application.Hprp.Store;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;

namespace Hemo.Pdf.Application.Hprp.Studio;

public sealed class HprpBlankTemplateRequest
{
    public string TemplateId { get; set; } = "";

    public string DisplayName { get; set; } = "";

    /// <summary>A4 only (the designer page composer supports A4 portrait/landscape).</summary>
    public string? PaperSize { get; set; }

    /// <summary>portrait | landscape.</summary>
    public string? Orientation { get; set; }

    /// <summary>th | en.</summary>
    public string? Language { get; set; }

    /// <summary>Optional library header preset id (e.g. clinical-header-thaiur).</summary>
    public string? HeaderPreset { get; set; }

    /// <summary>
    /// null/empty = sample data only (no Web.Api endpoint yet). Otherwise an existing patient-form report whose
    /// Web.Api report-data endpoint (and sample) the new template reuses.
    /// </summary>
    public string? DataSourceTemplateId { get; set; }

    public string? Note { get; set; }
}

public sealed class HprpDuplicateTemplateRequest
{
    public string NewTemplateId { get; set; } = "";

    public string? DisplayName { get; set; }

    /// <summary>Source variant to copy (default = default variant).</summary>
    public string? SourceVariant { get; set; }

    public string? Note { get; set; }
}

public sealed class HprpTemplateCreateResult
{
    public required string TemplateId { get; init; }

    public required HprpTemplateRevision Revision { get; init; }

    /// <summary>sample-only | report:{templateId}</summary>
    public required string DataSource { get; init; }

    public bool EnabledByDefault { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed class HprpDataSourceOption
{
    /// <summary>sample-only | report</summary>
    public required string Kind { get; init; }

    public string? TemplateId { get; init; }

    public required string Label { get; init; }

    public string? ReportDataPath { get; init; }

    public bool HasSample { get; init; }

    public string? Note { get; init; }
}

/// <summary>Studio home: overview rows, new blank template, duplicate, data-source options (Phase 3).</summary>
public sealed class HprpStudioTemplateService
{
    public const string SampleOnly = "sample-only";

    private readonly LayeredHprpTemplateStore _layers;
    private readonly IHprpTemplateRevisionStore _revisions;
    private readonly HprpTemplateEditService _edits;
    private readonly HprpTemplateEnablementService _enablement;
    private readonly HprpPackService _pack;
    private readonly HprpHeaderPresetStore _headers;

    public HprpStudioTemplateService(
        LayeredHprpTemplateStore layers,
        IHprpTemplateRevisionStore revisions,
        HprpTemplateEditService edits,
        HprpTemplateEnablementService enablement,
        HprpPackService pack,
        HprpHeaderPresetStore headers)
    {
        _layers = layers;
        _revisions = revisions;
        _edits = edits;
        _enablement = enablement;
        _pack = pack;
        _headers = headers;
    }

    public bool Exists(string templateId) => _layers.TemplateIdExists(templateId);

    /// <summary>Existing patient-form reports whose Web.Api report-data a new template can reuse.</summary>
    public IReadOnlyList<HprpDataSourceOption> DataSources()
    {
        var list = new List<HprpDataSourceOption>
        {
            new()
            {
                Kind = SampleOnly,
                Label = "ข้อมูลตัวอย่างเท่านั้น (Sample only)",
                HasSample = true,
                Note = "ยังไม่มี endpoint ข้อมูลจริงใน Web.Api — พิมพ์จาก HemoPro ไม่ได้จนกว่าจะเพิ่ม endpoint/adapter",
            },
        };

        foreach (var package in _layers.Files.ListCachedPackages()
                     .Where(p => HprpTemplatePaths.IsDefaultVariant(HprpTemplatePaths.NormalizeVariant(p.Manifest.Variant)))
                     .OrderBy(p => p.Manifest.Id, StringComparer.OrdinalIgnoreCase))
        {
            var id = package.Manifest.Id;
            if (ReportDataFetchRegistry.Resolve(id, package.Manifest) != ReportDataFetchKind.FormPatientByAdapter)
                continue;
            if (!string.Equals(package.Manifest.Ui?.EntryMode ?? "patient", "patient", StringComparison.OrdinalIgnoreCase))
                continue;

            list.Add(new HprpDataSourceOption
            {
                Kind = "report",
                TemplateId = id,
                Label = string.IsNullOrWhiteSpace(package.Manifest.DisplayName) ? id : package.Manifest.DisplayName,
                ReportDataPath = ReportDataFetchRegistry.ResolveFormReportDataPath(package.Manifest, id),
                HasSample = HprpStudioSamplePayloads.TryLoad(_pack.TemplatesRoot, id) is not null,
            });
        }

        return list;
    }

    /// <summary>One row per (template, variant) with layer status, last edit and tenant overrides.</summary>
    public IReadOnlyList<HprpOverviewRow> Overview()
    {
        var heads = _revisions.ListLayerHeads();
        var rows = new List<HprpOverviewRow>();
        foreach (var package in _layers.ListCachedPackages())
        {
            var manifest = package.Manifest;
            var id = manifest.Id;
            var variant = HprpTemplatePaths.NormalizeVariant(manifest.Variant);
            var mine = heads
                .Where(h => string.Equals(h.TemplateId, id, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(h.Variant, variant, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var global = mine.FirstOrDefault(h => h.TenantCode.Length == 0);
            var fileSeed = _layers.Files.TryGetExact(id, variant) is not null;
            var last = mine.OrderByDescending(h => h.CreatedAt).ThenByDescending(h => h.Id).FirstOrDefault();
            var kind = ReportDataFetchRegistry.Resolve(id, manifest);
            var hasFileSample = HprpStudioSamplePayloads.ListScenarios(_pack.TemplatesRoot, id).Count > 0;
            var enablement = _enablement.Evaluate(null, id);
            rows.Add(new HprpOverviewRow
            {
                Id = id,
                Variant = variant,
                DisplayName = string.IsNullOrWhiteSpace(manifest.DisplayName) ? id : manifest.DisplayName,
                LayoutMode = manifest.LayoutMode ?? HprpLayoutModes.Composition,
                LayoutKind = manifest.LayoutKind,
                ProfileLabel = manifest.Ui?.ProfileLabel,
                Origin = fileSeed ? "file" : "db",
                Kind = !HprpTemplatePaths.IsDefaultVariant(variant) ? "variant" : fileSeed ? "default" : "new",
                Layer = global is not null && global.Action != HprpRevisionActions.Reset ? HprpLayerScopes.Global : LayeredHprpTemplateStore.FileLayer,
                GlobalRevision = global is not null && global.Action != HprpRevisionActions.Reset ? global.Revision : null,
                GlobalRevisionId = global is not null && global.Action != HprpRevisionActions.Reset ? global.Id : null,
                TenantOverrides = mine
                    .Where(h => h.TenantCode.Length > 0 && h.Action != HprpRevisionActions.Reset)
                    .Select(h => new HprpOverviewOverride
                    {
                        TenantCode = h.TenantCode,
                        Revision = h.Revision,
                        RevisionId = h.Id,
                        CreatedBy = h.CreatedBy,
                        CreatedAt = h.CreatedAt,
                    })
                    .ToList(),
                LastRevision = last is null
                    ? null
                    : new HprpOverviewLastEdit
                    {
                        RevisionId = last.Id,
                        Revision = last.Revision,
                        Action = last.Action,
                        TenantCode = last.TenantCode.Length == 0 ? null : last.TenantCode,
                        CreatedBy = last.CreatedBy,
                        CreatedAt = last.CreatedAt,
                        ChangeSummary = last.ChangeSummary,
                    },
                DataSource = fileSeed || !string.IsNullOrWhiteSpace(manifest.Ui?.ReportDataPath)
                    ? kind.ToString()
                    : SampleOnly,
                ReportDataPath = kind == ReportDataFetchKind.FormPatientByAdapter
                    ? ReportDataFetchRegistry.ResolveFormReportDataPath(manifest, id)
                    : null,
                HasSample = hasFileSample || _layers.TryGetSample(null, id, variant) is not null,
                VisibleInMenu = manifest.Ui?.VisibleInMenu ?? true,
                EnabledDefault = enablement.Enabled,
                EnabledDefaultSource = enablement.Source,
                CanDuplicate = string.Equals(manifest.LayoutMode, HprpLayoutModes.Designer, StringComparison.OrdinalIgnoreCase),
            });
        }

        return rows
            .OrderBy(r => r.Kind == "new" ? 1 : 0)
            .ThenBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Variant == HprpTemplatePaths.DefaultVariant ? "" : r.Variant, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public HprpTemplateCreateResult CreateBlank(HprpBlankTemplateRequest request, string user)
    {
        var key = HprpTemplateEditService.CreateKey(request.TemplateId, null, HprpLayerScopes.Global, null);
        if (!string.Equals(key.TemplateId, (request.TemplateId ?? "").Trim(), StringComparison.Ordinal))
            throw new PdfGenerationBadRequestException("templateId is reserved (it maps to another engine id).");
        if (Exists(key.TemplateId))
            throw new HprpTemplateConflictException($"Template '{key.TemplateId}' already exists.");

        var paper = string.IsNullOrWhiteSpace(request.PaperSize) ? "A4" : request.PaperSize.Trim().ToUpperInvariant();
        if (paper != "A4")
            throw new PdfGenerationBadRequestException("Only A4 is supported by the designer page composer.");
        var orientation = string.IsNullOrWhiteSpace(request.Orientation) ? "portrait" : request.Orientation.Trim().ToLowerInvariant();
        if (orientation is not ("portrait" or "landscape"))
            throw new PdfGenerationBadRequestException("orientation must be portrait or landscape.");
        var language = string.IsNullOrWhiteSpace(request.Language) ? "th" : request.Language.Trim().ToLowerInvariant();
        if (language is not ("th" or "en"))
            throw new PdfGenerationBadRequestException("language must be th or en.");
        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? key.TemplateId : request.DisplayName.Trim();
        if (displayName.Length > 200)
            throw new PdfGenerationBadRequestException("displayName is too long (max 200).");

        string? headerPreset = null;
        if (!string.IsNullOrWhiteSpace(request.HeaderPreset))
        {
            headerPreset = HprpHeaderPresetStore.CanonicalId(request.HeaderPreset);
            if (_headers.TryGet(headerPreset) is null)
                throw new PdfGenerationBadRequestException($"Unknown header preset '{request.HeaderPreset}'.");
        }

        var warnings = new List<string>();
        string dataSource = SampleOnly;
        string? reportDataPath = null;
        JsonElement sample;
        if (string.IsNullOrWhiteSpace(request.DataSourceTemplateId))
        {
            sample = BlankSample(displayName);
            warnings.Add("Sample data only: there is no Web.Api report-data endpoint for this id yet, so HemoPro cannot print it with real data. It is hidden from the menu and disabled for all tenants.");
        }
        else
        {
            var option = DataSources().FirstOrDefault(o =>
                o.Kind == "report" && string.Equals(o.TemplateId, request.DataSourceTemplateId.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new PdfGenerationBadRequestException(
                    $"'{request.DataSourceTemplateId}' is not a patient-form report whose data can be reused.");
            dataSource = "report:" + option.TemplateId;
            reportDataPath = option.ReportDataPath;
            var fileSample = HprpStudioSamplePayloads.TryLoad(_pack.TemplatesRoot, option.TemplateId!);
            sample = fileSample ?? BlankSample(displayName);
            if (fileSample is null)
                warnings.Add($"'{option.TemplateId}' has no sample.json; a generic sample was used for the canvas.");
            warnings.Add("Uses the same Web.Api report-data endpoint as " + option.TemplateId + ". Created disabled for all tenants; enable it in the matrix when it is ready.");
        }

        var package = BuildBlankPackage(key.TemplateId, displayName, orientation, language, headerPreset, reportDataPath);
        var validation = HprpValidator.Validate(package);
        if (!validation.IsValid)
            throw new InvalidOperationException("Blank template is invalid: " + string.Join(" ", validation.Errors));

        var note = string.IsNullOrWhiteSpace(request.Note) ? "new blank template" : request.Note;
        var revision = _edits.Save(key, package, user, note, sample);
        _enablement.Set(key.TemplateId, null, enabled: false, user, "new template starts disabled");
        return new HprpTemplateCreateResult
        {
            TemplateId = key.TemplateId,
            Revision = revision,
            DataSource = dataSource,
            EnabledByDefault = false,
            Warnings = warnings,
        };
    }

    /// <summary>Copies a designer template to a new id (global DB layer). Starts disabled for every tenant.</summary>
    public HprpTemplateCreateResult Duplicate(string sourceTemplateId, HprpDuplicateTemplateRequest request, string user)
    {
        var target = HprpTemplateEditService.CreateKey(request.NewTemplateId, null, HprpLayerScopes.Global, null);
        if (!string.Equals(target.TemplateId, (request.NewTemplateId ?? "").Trim(), StringComparison.Ordinal))
            throw new PdfGenerationBadRequestException("newTemplateId is reserved (it maps to another engine id).");
        if (Exists(target.TemplateId))
            throw new HprpTemplateConflictException($"Template '{target.TemplateId}' already exists.");

        var source = _layers.Resolve(null, sourceTemplateId, request.SourceVariant, includeTenant: false)
            ?? throw new KeyNotFoundException($"Template '{sourceTemplateId}' not found.");
        var manifest = source.Package.Manifest;
        if (!string.Equals(manifest.LayoutMode, HprpLayoutModes.Designer, StringComparison.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException(
                "Only designer-mode templates can be duplicated to a new id: other layouts are rendered by id-specific code.");

        var warnings = new List<string>();
        var sourceId = manifest.Id;
        var kind = ReportDataFetchRegistry.Resolve(sourceId, manifest);
        string? reportDataPath = null;
        var dataSource = SampleOnly;
        if (kind == ReportDataFetchKind.FormPatientByAdapter)
        {
            reportDataPath = ReportDataFetchRegistry.ResolveFormReportDataPath(manifest, sourceId);
            dataSource = "report:" + sourceId;
        }
        else
        {
            warnings.Add($"'{sourceId}' fetches data with id-specific code ({kind}); the copy has sample data only and is hidden from the menu.");
        }

        var node = HprpPackageJson.ToNode(source.Package)!.AsObject();
        var m = node["manifest"]!.AsObject();
        m["id"] = target.TemplateId;
        m.Remove("variant");
        m.Remove("layoutKind");
        m.Remove("layoutProfile");
        m["displayName"] = string.IsNullOrWhiteSpace(request.DisplayName)
            ? (manifest.DisplayName + " (สำเนา)")
            : request.DisplayName.Trim();
        m["version"] = "0.1.0";
        var ui = m["ui"] as JsonObject ?? new JsonObject();
        ui.Remove("role");
        ui.Remove("profileLabel");
        ui["entryMode"] = "patient";
        if (reportDataPath is null)
        {
            ui.Remove("reportDataPath");
            ui["visibleInMenu"] = false;
        }
        else
        {
            ui["reportDataPath"] = reportDataPath;
        }

        m["ui"] = ui;
        var package = HprpPackageJson.Deserialize(node.ToJsonString(), "duplicate:" + sourceId);
        var validation = HprpValidator.Validate(package);
        if (!validation.IsValid)
            throw new PdfGenerationBadRequestException("Copy is not valid: " + string.Join(" ", validation.Errors));

        var sample = HprpPackageJson.ReadSample(source.Revision?.Content)
            ?? HprpStudioSamplePayloads.TryLoad(_pack.TemplatesRoot, sourceId, source.Variant);
        if (sample is null)
            warnings.Add($"'{sourceId}' has no sample data; the canvas shows bindings only.");

        var note = string.IsNullOrWhiteSpace(request.Note) ? $"duplicated from {sourceId}/{source.Variant} ({source.Layer})" : request.Note;
        var revision = _edits.Save(target, package, user, note, sample);
        _enablement.Set(target.TemplateId, null, enabled: false, user, "duplicated template starts disabled");
        return new HprpTemplateCreateResult
        {
            TemplateId = target.TemplateId,
            Revision = revision,
            DataSource = dataSource,
            EnabledByDefault = false,
            Warnings = warnings,
        };
    }

    /// <summary>
    /// Field tree derived from a sample payload (for templates whose adapter has no schema file).
    /// Phase 6: each field carries a Thai <c>description</c> (<see cref="HprpFieldDescriptions"/>)
    /// and an <c>example</c> taken from the sample (first array item; text shortened).
    /// </summary>
    public static object DeriveSchema(
        string templateId,
        JsonElement sample,
        IReadOnlyDictionary<string, string>? descriptions = null)
    {
        var count = 0;
        string? Describe(string path, string name) => HprpFieldDescriptions.Describe(descriptions, path, name);
        List<object> Fields(JsonElement element, string prefix, int depth)
        {
            var list = new List<object>();
            if (element.ValueKind != JsonValueKind.Object || depth > 5)
                return list;
            foreach (var property in element.EnumerateObject())
            {
                if (++count > 400)
                    break;
                var path = prefix.Length == 0 ? property.Name : prefix + "." + property.Name;
                var value = property.Value;
                switch (value.ValueKind)
                {
                    case JsonValueKind.Object:
                        list.Add(new
                        {
                            path,
                            label = property.Name,
                            type = "object",
                            description = Describe(path, property.Name),
                            children = Fields(value, path, depth + 1),
                        });
                        break;
                    case JsonValueKind.Array:
                        var first = value.EnumerateArray().FirstOrDefault();
                        list.Add(new
                        {
                            path,
                            label = property.Name,
                            type = "array",
                            description = Describe(path, property.Name),
                            example = value.GetArrayLength() + " รายการ",
                            children = first.ValueKind == JsonValueKind.Object ? Fields(first, path + "[]", depth + 1) : new List<object>(),
                        });
                        break;
                    default:
                        list.Add(new
                        {
                            path,
                            label = property.Name,
                            type = value.ValueKind switch
                            {
                                JsonValueKind.Number => "number",
                                JsonValueKind.True or JsonValueKind.False => "boolean",
                                _ => "string",
                            },
                            description = Describe(path, property.Name),
                            example = HprpFieldDescriptions.Example(value, property.Name),
                        });
                        break;
                }
            }

            return list;
        }

        return new
        {
            dataAdapter = HprpDataAdapterIds.FlattenDto,
            displayName = templateId + " (from sample data)",
            derivedFromSample = true,
            fields = Fields(sample, "", 0),
        };
    }

    internal static HprpPackage BuildBlankPackage(
        string templateId,
        string displayName,
        string orientation,
        string language,
        string? headerPreset,
        string? reportDataPath)
    {
        var landscape = orientation == "landscape";
        const double margin = 2;
        var pageW = landscape ? 297.0 : 210.0;
        var pageH = landscape ? 210.0 : 297.0;
        var width = pageW - (2 * margin);
        var elements = new JsonArray();
        if (headerPreset is not null)
        {
            elements.Add(new JsonObject
            {
                ["id"] = "hdr",
                ["type"] = "header",
                ["band"] = "header",
                ["preset"] = headerPreset,
                ["place"] = "below",
                ["box"] = Box(0, 0, width, 27),
            });
        }

        elements.Add(new JsonObject
        {
            ["id"] = "title",
            ["type"] = "box-text",
            ["band"] = headerPreset is null ? "header" : "content",
            ["place"] = "below",
            ["box"] = Box(0, 0, width, 9),
            ["text"] = displayName,
            ["bind"] = "$.title",
            ["align"] = "center",
            ["chrome"] = new JsonObject { ["border"] = "none", ["fontSize"] = 13 },
        });
        elements.Add(new JsonObject
        {
            ["id"] = "content-placeholder",
            ["type"] = "box-text",
            ["band"] = "content",
            ["place"] = "below",
            ["box"] = Box(0, 0, width, 24),
            ["text"] = language == "en"
                ? "Content area: add elements from the left panel"
                : "พื้นที่เนื้อหา: เพิ่มองค์ประกอบจากแผงด้านซ้าย",
            ["align"] = "center",
            ["chrome"] = new JsonObject { ["border"] = "thin", ["headerFill"] = "#ffffff", ["fontSize"] = 9 },
        });
        elements.Add(new JsonObject
        {
            ["id"] = "footer-note",
            ["type"] = "box-text",
            ["band"] = "footer",
            ["place"] = "below",
            ["box"] = Box(0, 0, width, 6),
            ["text"] = language == "en" ? "Footer" : "ส่วนท้ายเอกสาร",
            ["align"] = "left",
            ["chrome"] = new JsonObject { ["border"] = "none", ["fontSize"] = 8 },
        });
        elements.Add(new JsonObject
        {
            ["id"] = "page-of",
            ["type"] = "page-of",
            ["band"] = "super-footer",
            ["place"] = "below",
            ["box"] = Box(margin, pageH - 5, width, 5),
            ["text"] = "{current} / {total}",
            ["align"] = "center",
            ["chrome"] = new JsonObject { ["border"] = "none", ["fontSize"] = 8 },
        });

        var ui = new JsonObject
        {
            ["entryMode"] = "patient",
            ["menuGroup"] = "custom",
            ["sortOrder"] = 900,
            ["visibleInMenu"] = reportDataPath is not null,
            ["parameters"] = new JsonArray(),
        };
        if (reportDataPath is not null)
            ui["reportDataPath"] = reportDataPath;

        var node = new JsonObject
        {
            ["manifest"] = new JsonObject
            {
                ["id"] = templateId,
                ["version"] = "0.1.0",
                ["displayName"] = displayName,
                ["engineVersion"] = 1,
                ["layoutMode"] = HprpLayoutModes.Designer,
                ["dataAdapter"] = HprpDataAdapterIds.FlattenDto,
                ["requiresSignature"] = false,
                ["language"] = language,
                ["ui"] = ui,
            },
            ["layout"] = new JsonObject
            {
                ["page"] = new JsonObject
                {
                    ["size"] = "A4",
                    ["orientation"] = orientation,
                    ["marginMm"] = margin,
                    ["spacingMode"] = "custom",
                    ["spacingMm"] = 0,
                    ["spacingBelowMm"] = 1.2,
                    ["spacingBesideMm"] = 0,
                    ["border"] = "none",
                },
                ["elements"] = elements,
            },
            ["labels"] = new JsonObject
            {
                ["th"] = new JsonObject { ["title"] = displayName },
                ["en"] = new JsonObject { ["title"] = displayName },
            },
        };
        return HprpPackageJson.Deserialize(node.ToJsonString(), "blank:" + templateId);
    }

    internal static JsonElement BlankSample(string displayName)
    {
        var node = new JsonObject
        {
            ["title"] = displayName,
            ["reportDate"] = "01/01/2569",
            ["patient"] = new JsonObject { ["hn"] = "0000000", ["name"] = "ผู้ป่วยตัวอย่าง", ["unit"] = "หน่วยไตเทียม" },
            ["header"] = new JsonObject
            {
                ["logoBase64"] = null,
                ["patient"] = new JsonObject
                {
                    ["name"] = "ผู้ป่วยตัวอย่าง",
                    ["hn"] = "0000000",
                    ["age"] = 60,
                    ["coverage"] = "สปสช.",
                    ["diagnosis"] = "ESRD",
                },
                ["unit"] = new JsonObject { ["id"] = -1, ["fullName"] = "หน่วยไตเทียม" },
            },
            ["_sample"] = new JsonObject { ["note"] = "ข้อมูลตัวอย่างสำหรับออกแบบเท่านั้น (sample only)" },
        };
        using var doc = JsonDocument.Parse(node.ToJsonString());
        return doc.RootElement.Clone();
    }

    private static JsonObject Box(double x, double y, double w, double h) => new()
    {
        ["xMm"] = x,
        ["yMm"] = y,
        ["wMm"] = w,
        ["hMm"] = h,
    };
}

public sealed class HprpOverviewRow
{
    public required string Id { get; init; }

    public required string Variant { get; init; }

    public required string DisplayName { get; init; }

    public required string LayoutMode { get; init; }

    public string? LayoutKind { get; init; }

    public string? ProfileLabel { get; init; }

    /// <summary>file = has a file seed; db = created in Studio (DB only).</summary>
    public required string Origin { get; init; }

    /// <summary>default | variant | new</summary>
    public required string Kind { get; init; }

    /// <summary>What renders for tenants without an override: global (DB edit) | file.</summary>
    public required string Layer { get; init; }

    public int? GlobalRevision { get; init; }

    public long? GlobalRevisionId { get; init; }

    public IReadOnlyList<HprpOverviewOverride> TenantOverrides { get; init; } = [];

    public HprpOverviewLastEdit? LastRevision { get; init; }

    public required string DataSource { get; init; }

    public string? ReportDataPath { get; init; }

    public bool HasSample { get; init; }

    public bool VisibleInMenu { get; init; }

    public bool EnabledDefault { get; init; }

    public required string EnabledDefaultSource { get; init; }

    public bool CanDuplicate { get; init; }
}

public sealed class HprpOverviewOverride
{
    public required string TenantCode { get; init; }

    public int Revision { get; init; }

    public long RevisionId { get; init; }

    public required string CreatedBy { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class HprpOverviewLastEdit
{
    public long RevisionId { get; init; }

    public int Revision { get; init; }

    public required string Action { get; init; }

    public string? TenantCode { get; init; }

    public required string CreatedBy { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public string ChangeSummary { get; init; } = "";
}

public sealed class HprpTemplateConflictException(string message) : Exception(message);
