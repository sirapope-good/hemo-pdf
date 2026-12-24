using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Hemo.Pdf.Application.Hprp.Store;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Models.Hemosheet;

namespace Hemo.Pdf.Application.Hprp.Studio;

/// <summary>A designer template a tenant's report can be assigned to (clinical-03 variant).</summary>
public sealed class HprpAssignableTemplate
{
    public required string TemplateId { get; init; }

    /// <summary>Template key (manifest.variant).</summary>
    public required string Variant { get; init; }

    public required string DisplayName { get; init; }

    public string? LayoutKind { get; init; }

    public string? LayoutProfile { get; init; }

    /// <summary>file | global | tenant.</summary>
    public required string Layer { get; init; }

    /// <summary>Set for templates that only exist for one tenant (scope=tenant).</summary>
    public string? TenantCode { get; init; }

    /// <summary>Shipped seed (default-designer / thaiur-designer / rama-designer).</summary>
    public bool BuiltIn { get; init; }

    public string? BasedOn { get; init; }
}

/// <summary>What prints for a tenant's report, and why.</summary>
public sealed class HprpEffectiveAssignment
{
    public required string TenantCode { get; init; }

    public required string ReportId { get; init; }

    public HprpReportBinding? Binding { get; init; }

    /// <summary>binding | pdfLayoutVariant | baseline (see <see cref="HemosheetTemplateSources"/>).</summary>
    public required string Source { get; init; }

    public required string Variant { get; init; }

    public string? DisplayName { get; init; }

    /// <summary>Why the assigned template is not used (printing fell back). Null when it is used or none is assigned.</summary>
    public string? BindingProblem { get; init; }

    /// <summary>Layout profile used to compute the fallback (from the request; HemoAdmin owns the real value).</summary>
    public required string AssumedLayoutProfile { get; init; }

    public string? AssumedPdfLayoutVariant { get; init; }
}

public sealed class HprpAssignReportRequest
{
    /// <summary>Template key to print (manifest.variant), e.g. <c>newclinic</c> or <c>thaiur-designer</c>.</summary>
    public string Variant { get; set; } = "";

    public string? Note { get; set; }
}

public sealed class HprpSaveAsNewTemplateRequest
{
    /// <summary>New template key: lower-case a-z 0-9 _ - (max 64), not default / thaiur / rama / a built-in designer name.</summary>
    public string Key { get; set; } = "";

    public string? DisplayName { get; set; }

    /// <summary>Template key to copy (default = <c>default-designer</c>). Ignored when <see cref="Package"/> is sent.</summary>
    public string? SourceVariant { get; set; }

    /// <summary>Copy what renders for this tenant (its override of the source), instead of the global/file source.</summary>
    public string? SourceTenant { get; set; }

    /// <summary>Copy the editor's current (possibly unsaved) content instead of a stored template.</summary>
    public HprpStudioPackageDto? Package { get; set; }

    /// <summary>global (default: every tenant may be assigned to it) | tenant (only <see cref="TenantCode"/> sees it).</summary>
    public string? Scope { get; set; }

    public string? TenantCode { get; set; }

    /// <summary>Optional: assign the new template to this tenant right away.</summary>
    public string? AssignToTenant { get; set; }

    public string? Note { get; set; }
}

public sealed class HprpSaveAsNewTemplateResult
{
    public required string TemplateId { get; init; }

    public required string Variant { get; init; }

    public required string Scope { get; init; }

    public string? TenantCode { get; init; }

    public required HprpTemplateRevision Revision { get; init; }

    public HprpReportBinding? Assignment { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// HEM-1074 report assignment (Studio): tenant → designer template for clinical-03, and "save as new template" that
/// clones a designer template under a new key while keeping its role and data contract, so it can be assigned
/// without code changes or a deploy.
/// </summary>
public sealed class HprpReportAssignmentService
{
    public const int SortOrderCustom = 50;

    /// <summary>Reports that support assignment (positional data contract implemented by the hemosheet engine).</summary>
    public static readonly IReadOnlyList<string> SupportedReports = [ClinicalReportCatalog.HemodialysisRecord];

    private static readonly Regex SafeTenant = new("^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);

    private readonly LayeredHprpTemplateStore _layers;
    private readonly IHprpTemplateRevisionStore _revisions;
    private readonly IHprpReportBindingStore _bindings;
    private readonly HprpTemplateEditService _edits;
    private readonly HprpPackService _pack;

    public HprpReportAssignmentService(
        LayeredHprpTemplateStore layers,
        IHprpTemplateRevisionStore revisions,
        IHprpReportBindingStore bindings,
        HprpTemplateEditService edits,
        HprpPackService pack)
    {
        _layers = layers;
        _revisions = revisions;
        _bindings = bindings;
        _edits = edits;
        _pack = pack;
    }

    public static string NormalizeReport(string? reportId)
    {
        var id = ClinicalReportCatalog.ResolveEngineTemplateId((reportId ?? "").Trim());
        if (!SupportedReports.Contains(id, StringComparer.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException(
                $"Report '{reportId}' does not support template assignment (supported: {string.Join(", ", SupportedReports)}).");
        return ClinicalReportCatalog.HemodialysisRecord;
    }

    public static string NormalizeTenant(string? tenantCode)
    {
        var tenant = TenantCodeNormalizer.Normalize(tenantCode);
        if (!SafeTenant.IsMatch(tenant))
            throw new PdfGenerationBadRequestException("A valid tenant code is required.");
        return tenant;
    }

    /// <summary>
    /// Designer templates of <paramref name="reportId"/> that can be assigned: built-in seeds, Studio-created global
    /// templates and (when <paramref name="tenantCode"/> is given) that tenant's own templates.
    /// </summary>
    public IReadOnlyList<HprpAssignableTemplate> Assignable(string reportId, string? tenantCode = null)
    {
        var id = NormalizeReport(reportId);
        var tenant = string.IsNullOrWhiteSpace(tenantCode) ? "" : TenantCodeNormalizer.Normalize(tenantCode);
        var list = new Dictionary<string, HprpAssignableTemplate>(StringComparer.OrdinalIgnoreCase);
        foreach (var layer in _layers.ListAllLayers())
        {
            var manifest = layer.Package.Manifest;
            if (!string.Equals(ClinicalReportCatalog.ResolveEngineTemplateId(manifest.Id ?? ""), id, StringComparison.OrdinalIgnoreCase))
                continue;
            if (layer.TenantCode.Length > 0 && !string.Equals(layer.TenantCode, tenant, StringComparison.Ordinal))
                continue;
            var variant = HprpTemplatePaths.NormalizeVariant(layer.Variant);
            if (!HemosheetVariantResolver.TryNormalizeTemplateKey(variant, out var key)
                || !HemosheetVariantResolver.IsUsableDesignerTemplate(layer.Package, key, out _))
                continue;

            // Tenant layer > global > file for the same key (what TryGetCached would render for that tenant).
            var rank = layer.TenantCode.Length > 0 ? 3 : layer.Layer == HprpLayerScopes.Global ? 2 : 1;
            if (list.TryGetValue(key, out var existing) && Rank(existing) >= rank)
                continue;

            list[key] = new HprpAssignableTemplate
            {
                TemplateId = id,
                Variant = key,
                DisplayName = string.IsNullOrWhiteSpace(manifest.Ui?.ProfileLabel)
                    ? (string.IsNullOrWhiteSpace(manifest.DisplayName) ? key : manifest.DisplayName)
                    : manifest.Ui!.ProfileLabel!,
                LayoutKind = manifest.LayoutKind,
                LayoutProfile = manifest.LayoutProfile,
                Layer = layer.TenantCode.Length > 0 ? HprpLayerScopes.Tenant : layer.Layer,
                TenantCode = layer.TenantCode.Length > 0 ? layer.TenantCode : null,
                BuiltIn = HemosheetVariantResolver.IsDesignerVariant(key),
                BasedOn = manifest.Ui?.BasedOn,
            };
        }

        return list.Values
            .OrderBy(t => t.BuiltIn ? 0 : 1)
            .ThenBy(t => t.Variant, StringComparer.OrdinalIgnoreCase)
            .ToList();

        static int Rank(HprpAssignableTemplate t) => t.Layer == HprpLayerScopes.Tenant ? 3 : t.Layer == HprpLayerScopes.Global ? 2 : 1;
    }

    /// <summary>Active assignments (every tenant) with the effective result of each.</summary>
    public IReadOnlyList<HprpEffectiveAssignment> List()
    {
        _layers.InvalidateBindings();
        return _layers.ListReportBindings()
            .Select(b => Effective(b.TenantCode, b.ReportId, null, null))
            .ToList();
    }

    /// <summary>
    /// What prints for the tenant's report. hemo-pdf does not know the tenant's HemoAdmin layout profile /
    /// pdfLayoutVariant, so the fallback (no binding, or binding unusable) is computed for the values passed in.
    /// </summary>
    public HprpEffectiveAssignment Effective(string tenantCode, string reportId, string? layoutProfile, string? pdfLayoutVariant)
    {
        var tenant = NormalizeTenant(tenantCode);
        var id = NormalizeReport(reportId);
        if (!Enum.TryParse(layoutProfile, ignoreCase: true, out HemosheetLayoutProfile profile))
            profile = HemosheetLayoutProfile.Default;

        var binding = _bindings.ListLog(tenant, id, 1).FirstOrDefault();
        var selection = HemosheetVariantResolver.Select(_layers, tenant, id, profile, pdfLayoutVariant);
        var package = _layers.TryGetCached(tenant, id, selection.Variant);
        return new HprpEffectiveAssignment
        {
            TenantCode = tenant,
            ReportId = id,
            Binding = binding is { IsCleared: false } ? binding : null,
            Source = selection.Source,
            Variant = selection.Variant,
            DisplayName = package is null
                ? null
                : string.IsNullOrWhiteSpace(package.Manifest.Ui?.ProfileLabel) ? package.Manifest.DisplayName : package.Manifest.Ui!.ProfileLabel,
            BindingProblem = selection.BindingProblem,
            AssumedLayoutProfile = profile.ToString(),
            AssumedPdfLayoutVariant = string.IsNullOrWhiteSpace(pdfLayoutVariant) ? null : pdfLayoutVariant.Trim(),
        };
    }

    public HprpReportBinding Assign(string tenantCode, string reportId, HprpAssignReportRequest request, string user)
    {
        var tenant = NormalizeTenant(tenantCode);
        var id = NormalizeReport(reportId);
        if (!HemosheetVariantResolver.TryNormalizeTemplateKey(request.Variant, out var key))
            throw new PdfGenerationBadRequestException(
                $"Invalid template key '{request.Variant}': use a designer template (not default / thaiur / rama).");

        var package = _layers.TryGetCached(tenant, id, key);
        if (!HemosheetVariantResolver.IsUsableDesignerTemplate(package, key, out var problem))
            throw new PdfGenerationBadRequestException($"Cannot assign: {problem}.");

        var entry = _bindings.Append(tenant, id, id, key, HprpTemplateEnablementService.User(user), request.Note);
        _layers.InvalidateBindings();
        return entry;
    }

    public HprpReportBinding Clear(string tenantCode, string reportId, string user, string? note)
    {
        var tenant = NormalizeTenant(tenantCode);
        var id = NormalizeReport(reportId);
        var current = _bindings.ListLog(tenant, id, 1).FirstOrDefault();
        if (current is null || current.IsCleared)
            throw new KeyNotFoundException($"Tenant '{tenant}' has no template assigned for {id}.");

        var entry = _bindings.Append(tenant, id, null, null, HprpTemplateEnablementService.User(user), note);
        _layers.InvalidateBindings();
        return entry;
    }

    public IReadOnlyList<HprpReportBinding> Log(string? tenantCode, string? reportId, int take) =>
        _bindings.ListLog(
            string.IsNullOrWhiteSpace(tenantCode) ? null : TenantCodeNormalizer.Normalize(tenantCode),
            string.IsNullOrWhiteSpace(reportId) ? null : NormalizeReport(reportId),
            take);

    /// <summary>
    /// "Save as new template": copies a clinical-03 designer template (stored, or the editor's content) to a new key.
    /// Keeps <c>layoutMode</c>, <c>layoutKind</c>, <c>layoutProfile</c>, <c>dataAdapter</c> (data contract) and sets
    /// <c>ui.role = hemosheetDesignerVariant</c>, so the copy prints through the same engine and can be assigned.
    /// </summary>
    public HprpSaveAsNewTemplateResult SaveAsNew(string reportId, HprpSaveAsNewTemplateRequest request, string user)
    {
        var id = NormalizeReport(reportId);
        if (!HemosheetVariantResolver.TryNormalizeTemplateKey(request.Key, out var key)
            || HemosheetVariantResolver.IsDesignerVariant(key))
            throw new PdfGenerationBadRequestException(
                $"Invalid template key '{request.Key}': use lower-case a-z, 0-9, '-' or '_' (max 64), not default / thaiur / rama / a built-in designer name.");

        var scope = string.IsNullOrWhiteSpace(request.Scope) ? HprpLayerScopes.Global : request.Scope.Trim().ToLowerInvariant();
        var target = HprpTemplateEditService.CreateKey(id, key, scope, request.TenantCode);
        if (KeyExists(id, key))
            throw new HprpTemplateConflictException($"Template key '{key}' already exists for {id}.");

        var warnings = new List<string>();
        HprpPackage source;
        string sourceLabel;
        JsonElement? sample = null;
        if (request.Package is not null)
        {
            source = request.Package.ToPackage("save-as:" + key);
            sourceLabel = "editor content of " + HprpTemplatePaths.NormalizeVariant(request.Package.Manifest.Variant);
            sample = request.Package.Sample;
        }
        else
        {
            var sourceVariant = string.IsNullOrWhiteSpace(request.SourceVariant) ? "default-designer" : request.SourceVariant.Trim().ToLowerInvariant();
            var resolved = _layers.Resolve(
                    string.IsNullOrWhiteSpace(request.SourceTenant) ? null : request.SourceTenant,
                    id,
                    sourceVariant,
                    includeTenant: !string.IsNullOrWhiteSpace(request.SourceTenant))
                ?? throw new KeyNotFoundException($"Template '{id}/{sourceVariant}' not found.");
            if (!string.Equals(HprpTemplatePaths.NormalizeVariant(resolved.Package.Manifest.Variant), sourceVariant, StringComparison.OrdinalIgnoreCase))
                throw new KeyNotFoundException($"Template '{id}/{sourceVariant}' not found.");
            source = resolved.Package;
            sourceLabel = $"{sourceVariant} ({resolved.Layer}{(resolved.TenantCode.Length > 0 ? ":" + resolved.TenantCode : "")})";
            sample = HprpPackageJson.ReadSample(resolved.Revision?.Content);
        }

        var manifest = source.Manifest;
        if (!string.Equals(ClinicalReportCatalog.ResolveEngineTemplateId(manifest.Id ?? ""), id, StringComparison.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException($"Source is not a {id} template.");
        if (!HprpLayoutModes.IsDesigner(manifest))
            throw new PdfGenerationBadRequestException(
                "Only designer templates can be saved as a new assignable template (baselines are drawn by C# code).");
        if (!string.Equals(manifest.DataAdapter, HprpDataAdapterIds.HemosheetRecord, StringComparison.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException($"Source uses data adapter '{manifest.DataAdapter}', not '{HprpDataAdapterIds.HemosheetRecord}'.");

        var displayName = string.IsNullOrWhiteSpace(request.DisplayName)
            ? $"{(string.IsNullOrWhiteSpace(manifest.DisplayName) ? id : manifest.DisplayName)} – {key}"
            : request.DisplayName.Trim();
        if (displayName.Length > 200)
            throw new PdfGenerationBadRequestException("displayName is too long (max 200).");

        var node = HprpPackageJson.ToNode(source)!.AsObject();
        var m = node["manifest"]!.AsObject();
        m["id"] = id;
        m["variant"] = key;
        m["displayName"] = displayName;
        m["version"] = "1.0.0";
        m["layoutMode"] = HprpLayoutModes.Designer;
        m["dataAdapter"] = HprpDataAdapterIds.HemosheetRecord;
        if (m["layoutKind"] is null)
        {
            m["layoutKind"] = (manifest.LayoutProfile ?? "") switch
            {
                var p when p.Equals("ThaiUr", StringComparison.OrdinalIgnoreCase) => "ThaiUrForm",
                var p when p.Equals("Rama", StringComparison.OrdinalIgnoreCase) => "UniquePlanner",
                _ => "DefaultForm",
            };
            warnings.Add($"Source had no layoutKind; set to {m["layoutKind"]}.");
        }

        var ui = m["ui"] as JsonObject ?? new JsonObject();
        ui["role"] = HprpManifestUi.RoleHemosheetDesignerVariant;
        ui["profileLabel"] = displayName;
        ui["entryMode"] = "hemosheetList";
        ui["menuGroup"] = "clinical";
        ui["sortOrder"] = SortOrderCustom;
        ui["visibleInMenu"] = false;
        ui["basedOn"] = HprpTemplatePaths.NormalizeVariant(manifest.Variant);
        ui.Remove("reportDataPath");
        m["ui"] = ui;

        var package = HprpPackageJson.Deserialize(node.ToJsonString(), "save-as:" + key);
        var validation = HprpValidator.Validate(package);
        if (!validation.IsValid)
            throw new PdfGenerationBadRequestException("Copy is not valid: " + string.Join(" ", validation.Errors));
        var layoutIssues = HprpLayoutRules.Check(package.Layout);
        if (layoutIssues.Count > 0)
            throw new HprpLayoutRulesException(layoutIssues);

        sample ??= HprpStudioSamplePayloads.TryLoad(_pack.TemplatesRoot, id, manifest.Variant);
        var note = string.IsNullOrWhiteSpace(request.Note) ? $"saved as new template from {sourceLabel}" : request.Note;
        var revision = _edits.Save(target, package, user, note, sample);

        HprpReportBinding? assignment = null;
        if (!string.IsNullOrWhiteSpace(request.AssignToTenant))
        {
            if (target.IsTenantOverride && !string.Equals(TenantCodeNormalizer.Normalize(request.AssignToTenant), target.TenantCode, StringComparison.Ordinal))
                warnings.Add($"Not assigned: the template only exists for tenant '{target.TenantCode}'.");
            else
                assignment = Assign(request.AssignToTenant, id, new HprpAssignReportRequest { Variant = key, Note = note }, user);
        }

        return new HprpSaveAsNewTemplateResult
        {
            TemplateId = id,
            Variant = key,
            Scope = target.Scope,
            TenantCode = target.IsTenantOverride ? target.TenantCode : null,
            Revision = revision,
            Assignment = assignment,
            Warnings = warnings,
        };
    }

    private bool KeyExists(string id, string key) =>
        _layers.Files.TryGetExact(id, key) is not null
        || _revisions.ListLayerHeads().Any(h =>
            string.Equals(h.TemplateId, id, StringComparison.OrdinalIgnoreCase)
            && string.Equals(h.Variant, key, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Save rejected by <see cref="HprpLayoutRules"/> (the API maps it to the same 422 problem as Studio save).</summary>
public sealed class HprpLayoutRulesException : Exception
{
    public HprpLayoutRulesException(IReadOnlyList<HprpLayoutIssue> issues)
        : base(string.Join(" ", issues.Select(i => i.Message)))
    {
        Issues = issues;
    }

    public IReadOnlyList<HprpLayoutIssue> Issues { get; }
}
