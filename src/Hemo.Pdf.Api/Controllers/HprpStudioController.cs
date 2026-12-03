using Hemo.Pdf.Api.Auth;
using Hemo.Pdf.Application;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Application.Hprp.Store;
using Hemo.Pdf.Core.Abstractions;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Api.Controllers;

[ApiController]
[Authorize(Policy = HprpStudioAuthorization.ReadPolicy)]
[Route("api/hprp")]
public sealed class HprpStudioController : ControllerBase
{
    private readonly HprpPackService _pack;
    private readonly IHprpTemplateStore _store;
    private readonly ITenantContextAccessor _tenant;
    private readonly HprpTemplateOptions _options;
    private readonly HprpStudioPreviewService _preview;
    private readonly HprpTablePresetStore _presets;
    private readonly HprpHeaderPresetStore _headerPresets;
    private readonly HprpFragmentPresetStore _fragmentPresets;
    private readonly HprpAdapterSchemaStore _adapterSchemas;
    private readonly LayeredHprpTemplateStore? _layers;
    private readonly HprpTemplateEditService? _edits;

    public HprpStudioController(
        HprpPackService pack,
        IHprpTemplateStore store,
        ITenantContextAccessor tenant,
        IOptions<HprpTemplateOptions> options,
        HprpStudioPreviewService preview,
        HprpTablePresetStore presets,
        HprpHeaderPresetStore headerPresets,
        HprpFragmentPresetStore fragmentPresets,
        HprpAdapterSchemaStore adapterSchemas,
        LayeredHprpTemplateStore? layers = null,
        HprpTemplateEditService? edits = null)
    {
        _layers = layers;
        _edits = edits;
        _pack = pack;
        _store = store;
        _tenant = tenant;
        _options = options.Value;
        _preview = preview;
        _presets = presets;
        _headerPresets = headerPresets;
        _fragmentPresets = fragmentPresets;
        _adapterSchemas = adapterSchemas;
    }

    [HttpGet("catalog")]
    public IActionResult Catalog() =>
        Ok(HprpStudioCatalog.Describe(_presets, _headerPresets, _adapterSchemas, _fragmentPresets));

    [HttpGet("presets/tables")]
    public IActionResult ListTablePresets() => Ok(_presets.ListAll());

    [HttpGet("presets/tables/{presetId}")]
    public IActionResult GetTablePreset(string presetId)
    {
        var preset = _presets.TryGet(presetId);
        return preset is null ? NotFound() : Ok(preset);
    }

    [HttpPut("presets/tables/{presetId}")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public async Task<IActionResult> SaveTablePreset(
        string presetId,
        [FromBody] HprpTablePreset body,
        CancellationToken cancellationToken)
    {
        EnsureWritesEnabled();
        if (!string.Equals(body.Id, presetId, StringComparison.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException("preset id must match URL.");
        await _presets.SaveAsync(body, cancellationToken);
        var saved = _presets.TryGet(presetId) ?? body;
        return Ok(new
        {
            preset = saved,
            outputPath = Path.Combine(_presets.LibraryRoot, presetId.Trim() + ".json"),
        });
    }

    [HttpDelete("presets/tables/{presetId}")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult DeleteTablePreset(string presetId)
    {
        EnsureWritesEnabled();
        var result = _presets.DeleteLibrary(presetId);
        if (result.IsNotFound)
            return NotFound(new { error = result.Message, id = result.Id });
        if (result.IsSeedOnly)
            throw new PdfGenerationBadRequestException(result.Message ?? "Cannot delete seed table.");

        return Ok(new
        {
            id = result.Id,
            deletedPath = result.DeletedPath,
            fellBackToSeed = result.FellBackToSeed,
            message = result.Message,
        });
    }

    [HttpGet("presets/headers")]
    public IActionResult ListHeaderPresets() => Ok(_headerPresets.ListAll());

    [HttpGet("presets/headers/{presetId}")]
    public IActionResult GetHeaderPreset(string presetId)
    {
        var preset = _headerPresets.TryGet(presetId);
        return preset is null ? NotFound() : Ok(preset);
    }

    [HttpPut("presets/headers/{presetId}")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public async Task<IActionResult> SaveHeaderPreset(
        string presetId,
        [FromBody] Hemo.Pdf.Core.Hprp.Header.HprpHeaderPreset body,
        CancellationToken cancellationToken)
    {
        EnsureWritesEnabled();
        var canonical = HprpHeaderPresetStore.CanonicalId(presetId);
        var bodyCanonical = HprpHeaderPresetStore.CanonicalId(
            string.IsNullOrWhiteSpace(body.Id) ? presetId : body.Id);
        if (!string.Equals(bodyCanonical, canonical, StringComparison.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException("preset id must match URL.");

        await _headerPresets.SaveAsync(body, cancellationToken);
        var saved = _headerPresets.TryGet(canonical) ?? body;
        return Ok(new
        {
            preset = saved,
            outputPath = Path.Combine(_headerPresets.LibraryRoot, canonical + ".json"),
        });
    }

    [HttpDelete("presets/headers/{presetId}")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult DeleteHeaderPreset(string presetId)
    {
        EnsureWritesEnabled();
        var result = _headerPresets.DeleteLibrary(presetId);
        if (result.IsNotFound)
            return NotFound(new { error = result.Message, id = result.Id });
        if (result.IsSeedOnly)
            throw new PdfGenerationBadRequestException(result.Message ?? "Cannot delete seed header.");

        return Ok(new
        {
            id = result.Id,
            deletedPath = result.DeletedPath,
            fellBackToSeed = result.FellBackToSeed,
            message = result.Message,
        });
    }

    [HttpGet("presets/fragments")]
    public IActionResult ListFragmentPresets() => Ok(_fragmentPresets.ListAll());

    [HttpGet("presets/fragments/{presetId}")]
    public IActionResult GetFragmentPreset(string presetId)
    {
        var preset = _fragmentPresets.TryGet(presetId);
        return preset is null ? NotFound() : Ok(preset);
    }

    [HttpPut("presets/fragments/{presetId}")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public async Task<IActionResult> SaveFragmentPreset(
        string presetId,
        [FromBody] HprpFragmentPreset body,
        CancellationToken cancellationToken)
    {
        EnsureWritesEnabled();
        if (!string.Equals(body.Id, presetId, StringComparison.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException("preset id must match URL.");
        var errors = HprpFragmentValidator.Validate(body);
        if (errors.Count > 0)
            return BadRequest(new { errors });
        await _fragmentPresets.SaveAsync(body, cancellationToken);
        var saved = _fragmentPresets.TryGet(presetId) ?? body;
        return Ok(new
        {
            preset = saved,
            outputPath = Path.Combine(_fragmentPresets.LibraryRoot, presetId.Trim() + ".json"),
        });
    }

    [HttpDelete("presets/fragments/{presetId}")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public IActionResult DeleteFragmentPreset(string presetId)
    {
        EnsureWritesEnabled();
        var result = _fragmentPresets.DeleteLibrary(presetId);
        if (result.IsNotFound)
            return NotFound(new { error = result.Message, id = result.Id });
        if (result.IsSeedOnly)
            throw new PdfGenerationBadRequestException(result.Message ?? "Cannot delete seed fragment.");

        return Ok(new
        {
            id = result.Id,
            deletedPath = result.DeletedPath,
            fellBackToSeed = result.FellBackToSeed,
            message = result.Message,
        });
    }

    [HttpGet("adapters/{dataAdapterId}/schema")]
    public IActionResult GetAdapterSchema(string dataAdapterId)
    {
        var schema = _adapterSchemas.TryGet(dataAdapterId);
        return schema is null ? NotFound() : Ok(schema);
    }

    [HttpGet("packages")]
    public IActionResult List()
    {
        var items = _store.ListCachedPackages()
            .Select(p => new HprpStudioListItemDto
            {
                Id = p.Manifest.Id,
                Variant = p.Manifest.Variant,
                DisplayName = p.Manifest.DisplayName,
                LayoutKind = p.Manifest.LayoutKind,
                LayoutProfile = p.Manifest.LayoutProfile,
                ProfileLabel = p.Manifest.Ui?.ProfileLabel,
                SourcePath = p.SourcePath,
                Packed = p.SourcePath.EndsWith(HprpEngine.FileExtension, StringComparison.OrdinalIgnoreCase),
            })
            .ToList();
        return Ok(items);
    }

    [HttpGet("packages/{templateId}")]
    public IActionResult Get(
        string templateId,
        [FromQuery] string? variant,
        [FromQuery] string? scope = null,
        [FromQuery] string? tenant = null)
    {
        if (_layers is not null)
        {
            // scope: (empty) = what renders for the request tenant; global = DB global layer or file;
            // tenant = with the given/request tenant's override; file = seed only.
            var normalizedScope = (scope ?? "").Trim().ToLowerInvariant();
            var tenantCode = string.IsNullOrWhiteSpace(tenant) ? RequestTenant() : tenant;
            var resolved = normalizedScope switch
            {
                "" or "resolved" or HprpLayerScopes.Tenant => _layers.Resolve(tenantCode, templateId, variant),
                HprpLayerScopes.Global => _layers.Resolve(null, templateId, variant, includeTenant: false),
                LayeredHprpTemplateStore.FileLayer => _layers.Resolve(null, templateId, variant, includeTenant: false, includeGlobal: false),
                _ => throw new PdfGenerationBadRequestException($"Invalid scope: '{scope}' (resolved | global | tenant | file)."),
            };
            if (resolved is null)
                return NotFound();

            Response.Headers["X-Hprp-Layer"] = resolved.Layer;
            if (resolved.Revision is { } head)
            {
                Response.Headers["X-Hprp-Revision"] = head.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture);
                Response.Headers["X-Hprp-Revision-Id"] = head.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            return Ok(HprpStudioPackageDto.FromPackage(resolved.Package));
        }

        var package = _store.TryGetCached(_tenant.TenantCode, templateId, variant)
            ?? _pack.ReadPackedFile(templateId, variant);
        if (package is null)
            return NotFound();

        return Ok(HprpStudioPackageDto.FromPackage(package));
    }

    [HttpPut("packages/{templateId}")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public async Task<IActionResult> Save(
        string templateId,
        [FromQuery] string? variant,
        [FromBody] HprpStudioPackageDto body,
        CancellationToken cancellationToken,
        [FromQuery] string? scope = null,
        [FromQuery] string? tenant = null,
        [FromQuery] string? note = null)
    {
        EnsureWritesEnabled();
        if (body.Manifest is null || string.IsNullOrWhiteSpace(body.Manifest.Id))
            throw new PdfGenerationBadRequestException("manifest.id is required.");
        if (!string.Equals(body.Manifest.Id, templateId, StringComparison.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException("manifest.id must match the URL templateId.");

        var resolvedVariant = string.IsNullOrWhiteSpace(variant)
            ? body.Manifest.Variant
            : variant;
        var package = body.ToPackage();
        var validation = _pack.Validate(package);
        if (!validation.IsValid)
            return BadRequest(new { errors = validation.Errors });

        if (_edits is not null)
        {
            // Template DB: Save appends a revision to the global layer (default) or a tenant override.
            var key = HprpTemplateEditService.CreateKey(
                templateId,
                resolvedVariant,
                scope,
                string.IsNullOrWhiteSpace(tenant) ? RequestTenant() : tenant);
            var revision = _edits.Save(key, package, HprpStudioAuthorization.UserName(User), note, body.Sample);
            return Ok(HprpRevisionDto.SaveResult(revision));
        }

        if (!string.IsNullOrWhiteSpace(scope) && !string.Equals(scope, HprpLayerScopes.Global, StringComparison.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException("scope=tenant requires the template DB (HemoPdf:TemplateDb:Provider).");

        // No template DB: write the unpacked folder the store loads (folder wins over
        // packages/*.hprp), then regenerate the packed copy from the same package.
        var result = await _pack.SaveToSourceAsync(package, resolvedVariant, cancellationToken);
        return Ok(result);
    }

    /// <summary>Tenant resolved by TenantMiddleware (claim or dev header); null when the request has none.</summary>
    private string? RequestTenant() =>
        HttpContext.Items.TryGetValue(TenantContextAccessor.HttpContextItemKey, out var value) ? value as string : null;

    [HttpGet("packages/{templateId}/samples")]
    public IActionResult ListSamples(string templateId)
    {
        var scenarios = HprpStudioSamplePayloads.ListScenarios(_pack.TemplatesRoot, templateId);
        var dbSample = scenarios.Count == 0 && _layers?.TryGetSample(RequestTenant(), templateId) is not null;
        if (dbSample)
            scenarios = [""];
        return Ok(scenarios.Select(s => new
        {
            id = string.IsNullOrEmpty(s) ? "default" : s,
            scenario = s,
            label = dbSample
                ? "ข้อมูลตัวอย่าง (sample data in DB)"
                : string.IsNullOrEmpty(s)
                ? "Full HD mock (print-shaped)"
                : string.Equals(s, "empty", StringComparison.OrdinalIgnoreCase)
                    ? "Empty grid (no mock)"
                    : s.ToUpperInvariant(),
        }));
    }

    [HttpGet("packages/{templateId}/sample-data")]
    public IActionResult GetSampleData(
        string templateId,
        [FromQuery] string? variant,
        [FromQuery] string? scenario)
    {
        var sample = HprpStudioSamplePayloads.TryLoad(
            _pack.TemplatesRoot,
            templateId,
            variant,
            scenario);
        if (sample is null && string.IsNullOrWhiteSpace(scenario))
            sample = _layers?.TryGetSample(RequestTenant(), templateId, variant);
        if (sample is null)
            return NotFound();

        return Ok(sample.Value);
    }

    [HttpPost("preview")]
    [EnableRateLimiting("PdfGeneration")]
    [Produces("application/pdf")]
    public async Task<IActionResult> Preview(
        [FromBody] HprpStudioPreviewRequest body,
        CancellationToken cancellationToken)
    {
        var pdfBytes = await _preview.PreviewAsync(body, cancellationToken);
        Response.Headers.CacheControl = "no-store";
        return File(pdfBytes, "application/pdf");
    }

    [HttpPost("validate")]
    public IActionResult Validate([FromBody] HprpStudioPackageDto body)
    {
        var validation = _pack.Validate(body.ToPackage());
        if (!validation.IsValid)
            return BadRequest(new { errors = validation.Errors });
        return Ok(new { valid = true });
    }

    [HttpPost("pack-from-templates")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public async Task<IActionResult> PackAll(CancellationToken cancellationToken)
    {
        EnsureWritesEnabled();
        var packed = await _pack.PackAllFromTemplatesAsync(cancellationToken);
        return Ok(packed);
    }

    [HttpPost("pack-from-templates/{templateId}")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public async Task<IActionResult> PackOne(string templateId, CancellationToken cancellationToken)
    {
        EnsureWritesEnabled();
        var packed = await _pack.PackTemplateIdAsync(templateId, cancellationToken);
        return Ok(packed);
    }

    private void EnsureWritesEnabled()
    {
        if (!_options.EnableHprpStudioWrite)
        {
            throw new PdfGenerationForbiddenException(
                "HPRP Studio writes are disabled. Set HemoPdf:EnableHprpStudioWrite=true (Development).");
        }
    }
}
