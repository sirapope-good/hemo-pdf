using System.Text.RegularExpressions;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;

namespace Hemo.Pdf.Application.Hprp.Store;

/// <summary>Writes to the DB layers. Every write appends a revision; nothing is updated in place.</summary>
public sealed class HprpTemplateEditService
{
    private static readonly Regex SafeId = new("^[A-Za-z0-9][A-Za-z0-9_-]*$", RegexOptions.CultureInvariant);
    private static readonly Regex SafeTenant = new("^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);

    private readonly IHprpTemplateRevisionStore _revisions;
    private readonly LayeredHprpTemplateStore _store;

    public HprpTemplateEditService(IHprpTemplateRevisionStore revisions, LayeredHprpTemplateStore store)
    {
        _revisions = revisions;
        _store = store;
    }

    /// <summary>Builds and validates a layer key from API input.</summary>
    public static HprpLayerKey CreateKey(string templateId, string? variant, string? scope, string? tenantCode)
    {
        var id = ClinicalReportCatalog.ResolveEngineTemplateId((templateId ?? "").Trim());
        if (!SafeId.IsMatch(id) || id.Length > 128)
            throw new PdfGenerationBadRequestException($"Invalid templateId: '{templateId}'.");

        var normalizedVariant = HprpTemplatePaths.NormalizeVariant(variant);
        if (!SafeId.IsMatch(normalizedVariant) || normalizedVariant.Length > 64)
            throw new PdfGenerationBadRequestException($"Invalid variant: '{variant}'.");

        var normalizedScope = string.IsNullOrWhiteSpace(scope) ? HprpLayerScopes.Global : scope.Trim().ToLowerInvariant();
        if (normalizedScope == HprpLayerScopes.Global)
            return new HprpLayerKey(id, normalizedVariant, "");

        if (normalizedScope != HprpLayerScopes.Tenant)
            throw new PdfGenerationBadRequestException($"Invalid scope: '{scope}' (global | tenant).");

        var tenant = TenantCodeNormalizer.Normalize(tenantCode);
        if (!SafeTenant.IsMatch(tenant))
            throw new PdfGenerationBadRequestException("scope=tenant requires a valid tenant code.");

        return new HprpLayerKey(id, normalizedVariant, tenant);
    }

    /// <summary>
    /// Appends a save. <paramref name="sample"/> replaces the stored sample payload; when null the sample of the
    /// layer being edited (or what it falls back to in the DB) is carried forward so Studio saves do not drop it.
    /// </summary>
    public HprpTemplateRevision Save(
        HprpLayerKey key,
        HprpPackage package,
        string user,
        string? note = null,
        System.Text.Json.JsonElement? sample = null)
    {
        var validation = HprpValidator.Validate(package);
        if (!validation.IsValid)
            throw new PdfGenerationBadRequestException("Invalid .hprp package: " + string.Join(" ", validation.Errors));
        if (!string.Equals(
                ClinicalReportCatalog.ResolveEngineTemplateId(package.Manifest.Id ?? ""),
                key.TemplateId,
                StringComparison.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException("manifest.id must match the templateId.");

        var current = Current(key);
        var revision = _revisions.Append(new HprpNewRevision
        {
            Key = key,
            Action = HprpRevisionActions.Save,
            Content = HprpPackageJson.Serialize(package, sample ?? HprpPackageJson.ReadSample(current?.Revision?.Content)),
            ChangeSummary = HprpChangeSummary.Describe(current?.Package, package, Baseline(key))
                + (sample is null ? "" : "; sample data updated"),
            Note = note,
            CreatedBy = User(user),
        });
        _store.InvalidateLayer(key);
        return revision;
    }

    /// <summary>Restores the content of <paramref name="revisionId"/> as a new revision on the same layer.</summary>
    public HprpTemplateRevision Revert(long revisionId, string user, string? note = null)
    {
        var target = _revisions.GetById(revisionId)
            ?? throw new KeyNotFoundException($"Revision {revisionId} not found.");
        if (target.Content is null || target.Action == HprpRevisionActions.Reset)
            throw new PdfGenerationBadRequestException(
                $"Revision {revisionId} is a reset (no content). Use reset to remove the layer instead.");

        var package = HprpPackageJson.Deserialize(target.Content, LayeredHprpTemplateStore.SourcePath(target));
        var validation = HprpValidator.Validate(package);
        if (!validation.IsValid)
            throw new PdfGenerationBadRequestException(
                $"Revision {revisionId} is not valid for this engine: " + string.Join(" ", validation.Errors));

        var current = Current(target.Key);
        var revision = _revisions.Append(new HprpNewRevision
        {
            Key = target.Key,
            Action = HprpRevisionActions.Revert,
            Content = target.Content,
            SourceRevision = target.Revision,
            ChangeSummary = $"revert to r{target.Revision}: " + HprpChangeSummary.Describe(current?.Package, package, Baseline(target.Key)),
            Note = note,
            CreatedBy = User(user),
        });
        _store.InvalidateLayer(target.Key);
        return revision;
    }

    /// <summary>Removes a DB layer (appends a reset revision); rendering falls back to the next layer.</summary>
    public HprpTemplateRevision Reset(HprpLayerKey key, string user, string? note = null)
    {
        var head = _revisions.GetHead(key);
        if (head is null || head.Action == HprpRevisionActions.Reset)
            throw new PdfGenerationBadRequestException($"Layer {key} has no saved content to reset.");

        var revision = _revisions.Append(new HprpNewRevision
        {
            Key = key,
            Action = HprpRevisionActions.Reset,
            Content = null,
            SourceRevision = head.Revision,
            ChangeSummary = key.IsTenantOverride
                ? "tenant override removed; falls back to global/file"
                : "global edit removed; falls back to file seed",
            Note = note,
            CreatedBy = User(user),
        });
        _store.InvalidateLayer(key);
        return revision;
    }

    /// <summary>What renders for this layer today, before the write (layer itself or what it falls back to).</summary>
    private HprpResolvedTemplate? Current(HprpLayerKey key) =>
        _store.Resolve(
            key.TenantCode,
            key.TemplateId,
            key.Variant,
            includeTenant: key.IsTenantOverride,
            includeGlobal: true);

    private static string Baseline(HprpLayerKey key) => key.IsTenantOverride ? "global/file template" : "file seed";

    private static string User(string? user)
    {
        var value = string.IsNullOrWhiteSpace(user) ? "unknown" : user.Trim();
        return value.Length > 256 ? value[..256] : value;
    }
}
