using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Api.Auth;
using Hemo.Pdf.Application;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Application.Hprp.Library;
using Hemo.Pdf.Application.Hprp.Store;
using Hemo.Pdf.Application.Hprp.Studio;
using Hemo.Pdf.Core.Abstractions;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Library;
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
    private readonly HprpLibraryService? _library;
    private readonly HprpSaveGuard _guard;
    private readonly HprpTemplateDraftService? _drafts;
    private readonly HprpLiveSchemaBridge? _liveSchema;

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
        HprpSaveGuard guard,
        LayeredHprpTemplateStore? layers = null,
        HprpTemplateEditService? edits = null,
        HprpLibraryService? library = null,
        HprpTemplateDraftService? drafts = null,
        HprpLiveSchemaBridge? liveSchema = null)
    {
        _drafts = drafts;
        _liveSchema = liveSchema;
        _library = library;
        _guard = guard;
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
        [FromBody] System.Text.Json.JsonElement raw,
        CancellationToken cancellationToken)
    {
        EnsureWritesEnabled();
        var body = Typed<HprpTablePreset>(raw);
        if (!string.Equals(body.Id, presetId, StringComparison.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException("preset id must match URL.");
        if (_library is not null)
            return LibrarySave(HprpLibraryKinds.Tables, presetId, raw, () => _presets.TryGet(presetId));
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
        if (_library is not null)
            return LibraryArchive(HprpLibraryKinds.Tables, presetId);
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
        [FromBody] System.Text.Json.JsonElement raw,
        CancellationToken cancellationToken)
    {
        EnsureWritesEnabled();
        var body = Typed<Hemo.Pdf.Core.Hprp.Header.HprpHeaderPreset>(raw);
        var canonical = HprpHeaderPresetStore.CanonicalId(presetId);
        var bodyCanonical = HprpHeaderPresetStore.CanonicalId(
            string.IsNullOrWhiteSpace(body.Id) ? presetId : body.Id);
        if (!string.Equals(bodyCanonical, canonical, StringComparison.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException("preset id must match URL.");
        if (_library is not null)
            return LibrarySave(HprpLibraryKinds.Headers, canonical, raw, () => _headerPresets.TryGet(canonical));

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
        if (_library is not null)
            return LibraryArchive(HprpLibraryKinds.Headers, presetId);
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
        [FromBody] System.Text.Json.JsonElement raw,
        CancellationToken cancellationToken)
    {
        EnsureWritesEnabled();
        var body = Typed<HprpFragmentPreset>(raw);
        if (!string.Equals(body.Id, presetId, StringComparison.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException("preset id must match URL.");
        if (_library is not null)
            return LibrarySave(HprpLibraryKinds.Fragments, presetId, raw, () => _fragmentPresets.TryGet(presetId));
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
        if (_library is not null)
            return LibraryArchive(HprpLibraryKinds.Fragments, presetId);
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

    /// <summary>
    /// Field schema of a data adapter. HEM-1074: <c>hemosheet-record</c> is the live BE schema
    /// (<see cref="HprpLiveSchemaBridge"/>, local model fallback when Web.Api is off; never 404) merged with the
    /// Hemo-PDF computed branches; <c>?refresh=true</c> skips the schema cache. Other adapters: schema file.
    /// </summary>
    [HttpGet("adapters/{dataAdapterId}/schema")]
    public async Task<IActionResult> GetAdapterSchema(
        string dataAdapterId,
        CancellationToken cancellationToken,
        [FromQuery] bool refresh = false)
    {
        if (_liveSchema is not null && HprpLiveSchemaBridge.Handles(dataAdapterId))
        {
            var sample = HprpStudioSamplePayloads.TryLoad(_pack.TemplatesRoot, ClinicalReportCatalog.HemodialysisRecord);
            return Ok(await _liveSchema.GetHemosheetSchemaAsync(LiveSchemaRequest(refresh, sample), cancellationToken));
        }

        var schema = _adapterSchemas.TryGet(dataAdapterId);
        return schema is null ? NotFound() : Ok(schema);
    }

    /// <summary>Caller token + tenant forwarded to Web.Api for the live schema.</summary>
    private HprpLiveSchemaRequest LiveSchemaRequest(bool refresh, System.Text.Json.JsonElement? sample) => new()
    {
        Authorization = Request.Headers.Authorization.ToString() is { Length: > 0 } auth ? auth : null,
        TenantCode = RequestTenant() ?? (Request.Headers.TryGetValue("X-Tenant-Code", out var code) ? code.ToString() : null),
        Refresh = refresh,
        Sample = sample,
        Descriptions = HprpFieldDescriptions.Load(_pack.TemplatesRoot),
    };

    /// <summary>
    /// HEM-1074 strict binds: for <c>hemosheet-record</c> designer packages, every bind must be a field of the live
    /// schema (BE fields, computed branches, known <c>[name=...]</c> keys). Null when OK / not applicable.
    /// </summary>
    private async Task<HprpSchemaBindReport?> SchemaBindReportAsync(HprpPackage package, CancellationToken cancellationToken)
    {
        if (_liveSchema is null || !HprpLiveSchemaBridge.Handles(package.Manifest.DataAdapter))
            return null;
        var catalog = await _liveSchema.GetCatalogAsync(LiveSchemaRequest(false, null), cancellationToken);
        return HprpSchemaBindValidator.Validate(package.Layout, catalog);
    }

    private async Task<IActionResult?> StrictBindProblemAsync(HprpPackage package, bool strictBinds, CancellationToken cancellationToken)
    {
        if (!strictBinds)
            return null;
        var report = await SchemaBindReportAsync(package, cancellationToken);
        if (report is not { HasProblems: true })
            return null;
        var problem = new ProblemDetails
        {
            Type = "https://hemo-pdf/problems/bind-unknown",
            Title = "มี bind ที่ไม่มีในข้อมูลของระบบ จึงยังไม่ publish",
            Status = StatusCodes.Status422UnprocessableEntity,
            Detail = string.Join(" ", report.Issues.Select(i => i.MessageTh)),
            Instance = HttpContext?.Request.Path,
        };
        problem.Extensions["code"] = "bind-unknown";
        problem.Extensions["schemaSource"] = report.Source;
        problem.Extensions["errors"] = report.Issues.Select(i => new
        {
            element = i.Where,
            bind = i.Bind,
            status = i.Status.ToString(),
            message = i.Message,
            messageTh = i.MessageTh,
        }).ToList();
        problem.Extensions["traceId"] = HttpContext?.TraceIdentifier;
        return new ObjectResult(problem)
        {
            StatusCode = StatusCodes.Status422UnprocessableEntity,
            ContentTypes = { "application/problem+json" },
        };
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
        [FromQuery] string? note = null,
        [FromQuery] string? mode = null,
        [FromQuery] bool strictBinds = false)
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

        // HEM-1074 draft / publish: mode=draft stores the editor content without printing it. Layout rules are
        // reported (not enforced) so work in progress can be kept; publish runs the full save-guard.
        if (string.Equals(mode, "draft", StringComparison.OrdinalIgnoreCase))
        {
            if (_drafts is null)
                throw new PdfGenerationBadRequestException("Drafts require the template DB (HemoPdf:TemplateDb:Provider).");
            var draftKey = HprpTemplateEditService.CreateKey(
                templateId,
                resolvedVariant,
                scope,
                string.IsNullOrWhiteSpace(tenant) ? RequestTenant() : tenant);
            var draft = _drafts.SaveDraft(draftKey, package, body.Sample, HprpStudioAuthorization.UserName(User), note);
            return Ok(new { draft = HprpDraftDto.From(draft), issues = _guard.CheckRules(package) });
        }

        if (!string.IsNullOrWhiteSpace(mode) && !string.Equals(mode, "publish", StringComparison.OrdinalIgnoreCase))
            throw new PdfGenerationBadRequestException($"Invalid mode: '{mode}' (publish | draft).");

        // Phase 4.5 save-guard: reject layouts that would fail (or silently drop columns) at print time.
        var issues = await _guard.CheckAsync(body, templateId, resolvedVariant, cancellationToken);
        if (issues.Count > 0)
            return LayoutProblem(issues);
        if (await StrictBindProblemAsync(package, strictBinds, cancellationToken) is { } bindProblem)
            return bindProblem;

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

    /// <summary>HEM-1074: pending draft of a layer (not printed). 404 when there is none.</summary>
    [HttpGet("packages/{templateId}/draft")]
    public IActionResult GetDraft(
        string templateId,
        [FromQuery] string? variant,
        [FromQuery] string? scope = null,
        [FromQuery] string? tenant = null)
    {
        if (_drafts is null)
            return NotFound();
        var key = HprpTemplateEditService.CreateKey(templateId, variant, scope, string.IsNullOrWhiteSpace(tenant) ? RequestTenant() : tenant);
        if (_drafts.GetPending(key) is null)
            return NotFound();
        var (draft, body) = _drafts.ReadPending(key);
        return Ok(new { draft = HprpDraftDto.From(draft), package = body });
    }

    /// <summary>HEM-1074: every layer with a pending draft (Studio home / editor badge).</summary>
    [HttpGet("drafts")]
    public IActionResult ListDrafts() =>
        Ok(_drafts is null ? [] : _drafts.ListPending().Select(HprpDraftDto.From).ToList());

    /// <summary>HEM-1074: publish the pending draft (full save-guard), it prints from now on.</summary>
    [HttpPost("packages/{templateId}/publish")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    [EnableRateLimiting("PdfGeneration")]
    public async Task<IActionResult> PublishDraft(
        string templateId,
        CancellationToken cancellationToken,
        [FromQuery] string? variant = null,
        [FromQuery] string? scope = null,
        [FromQuery] string? tenant = null,
        [FromQuery] string? note = null,
        [FromQuery] bool strictBinds = false)
    {
        EnsureWritesEnabled();
        if (_drafts is null)
            throw new PdfGenerationBadRequestException("Drafts require the template DB (HemoPdf:TemplateDb:Provider).");
        var key = HprpTemplateEditService.CreateKey(templateId, variant, scope, string.IsNullOrWhiteSpace(tenant) ? RequestTenant() : tenant);
        if (_drafts.GetPending(key) is null)
            return NotFound(new { error = $"No draft for {key}." });
        var (_, body) = _drafts.ReadPending(key);
        var issues = await _guard.CheckAsync(body, key.TemplateId, key.Variant, cancellationToken);
        if (issues.Count > 0)
            return LayoutProblem(issues);
        if (await StrictBindProblemAsync(body.ToPackage(), strictBinds, cancellationToken) is { } bindProblem)
            return bindProblem;
        try
        {
            var revision = _drafts.Publish(key, HprpStudioAuthorization.UserName(User), note);
            return Ok(HprpRevisionDto.SaveResult(revision));
        }
        catch (KeyNotFoundException ex)
        {
            // Published / discarded by someone else between the check above and the atomic publish.
            return NotFound(new { error = ex.Message });
        }
        catch (HprpTemplateConflictException ex)
        {
            return Conflict(new { error = ex.Message });
        }
    }

    /// <summary>HEM-1074: throw away the pending draft (what prints does not change).</summary>
    [HttpDelete("packages/{templateId}/draft")]
    [Authorize(Policy = HprpStudioAuthorization.AdminPolicy)]
    public IActionResult DiscardDraft(
        string templateId,
        [FromQuery] string? variant = null,
        [FromQuery] string? scope = null,
        [FromQuery] string? tenant = null)
    {
        EnsureWritesEnabled();
        if (_drafts is null)
            return NotFound();
        var key = HprpTemplateEditService.CreateKey(templateId, variant, scope, string.IsNullOrWhiteSpace(tenant) ? RequestTenant() : tenant);
        if (_drafts.GetPending(key) is null)
            return NotFound(new { error = $"No draft for {key}." });
        return Ok(HprpDraftDto.From(_drafts.Discard(key, HprpStudioAuthorization.UserName(User), null)));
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

        // qe11: layered (DB) samples skip TryLoad's hemosheet context; still expose computed `thaiur` fields.
        if (ClinicalReportCatalog.IsHemodialysisRecord(ClinicalReportCatalog.ResolveEngineTemplateId(templateId)))
            sample = Hemo.Pdf.Sections.ThaiUr.ThaiUrDesignerFields.Enrich(sample.Value);

        return Ok(sample.Value);
    }

    [HttpPost("preview")]
    [EnableRateLimiting("PdfGeneration")]
    [Produces("application/pdf")]
    public async Task<IActionResult> Preview(
        [FromBody] HprpStudioPreviewRequest body,
        CancellationToken cancellationToken)
    {
        var result = await _preview.PreviewWithWarningsAsync(body, cancellationToken);
        Response.Headers.CacheControl = "no-store";
        // Phase 4.6 (S7): clamped cells / hidden rows. Count is exact; the list is capped so the
        // header stays small behind proxies. Non-ASCII is \u-escaped by System.Text.Json.
        Response.Headers[RenderWarningHeaders.Count] = result.Warnings.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (result.Warnings.Count > 0)
            Response.Headers[RenderWarningHeaders.List] = RenderWarningHeaders.Serialize(result.Warnings);
        return File(result.Pdf, "application/pdf");
    }

    /// <summary>
    /// Phase 6 (canvas vs PDF overlay): one page of the preview render as PNG.
    /// Same body as <c>preview</c> (incl. real-data <c>entityId</c>). Headers: X-Hprp-Page-Count,
    /// X-Hprp-Dpi and the render-warning headers.
    /// </summary>
    [HttpPost("preview-image")]
    [EnableRateLimiting("PdfGeneration")]
    [Produces("image/png")]
    public async Task<IActionResult> PreviewImage(
        [FromBody] HprpStudioPreviewRequest body,
        [FromQuery] int page = 1,
        [FromQuery] int dpi = 72,
        CancellationToken cancellationToken = default)
    {
        var result = await _preview.PreviewImagesAsync(body, dpi, cancellationToken);
        Response.Headers.CacheControl = "no-store";
        if (result is null)
            return Problem(statusCode: 422, title: "This template does not render through QuestPDF pages; use the PDF preview.");
        var index = Math.Clamp(page, 1, result.Pages.Count) - 1;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        Response.Headers["X-Hprp-Page-Count"] = result.Pages.Count.ToString(inv);
        Response.Headers["X-Hprp-Page"] = (index + 1).ToString(inv);
        Response.Headers["X-Hprp-Dpi"] = result.Dpi.ToString(inv);
        Response.Headers[RenderWarningHeaders.Count] = result.Warnings.Count.ToString(inv);
        if (result.Warnings.Count > 0)
            Response.Headers[RenderWarningHeaders.List] = RenderWarningHeaders.Serialize(result.Warnings);
        return File(result.Pages[index], "image/png");
    }

    /// <summary>
    /// Phase 5 (S9): printed section boxes (page, yMm, hMm) for a clinical-03 designer variant.
    /// Body = preview request (templateId, variant, optional package / data / sampleScenario).
    /// </summary>
    [HttpPost("designer-measure")]
    public async Task<IActionResult> DesignerMeasure(
        [FromBody] HprpStudioPreviewRequest body,
        CancellationToken cancellationToken)
    {
        var sections = await _preview.MeasureHemosheetDesignerAsync(body, cancellationToken);
        if (sections is null)
            return NotFound();
        return Ok(new { sections });
    }

    [HttpPost("validate")]
    public async Task<IActionResult> Validate([FromBody] HprpStudioPackageDto body, CancellationToken cancellationToken)
    {
        var package = body.ToPackage();
        var validation = _pack.Validate(package);
        // Phase 4: references (library presets, binds vs sample, designer widgets). Missing presets are errors;
        // bind paths not in the sample are warnings only.
        var references = HprpReferenceValidator.Validate(package, new HprpReferenceContext
        {
            LibraryHas = _library is not null
                ? _library.Exists
                : (kind, id) => kind switch
                {
                    HprpLibraryKinds.Tables => _presets.TryGet(id) is not null,
                    HprpLibraryKinds.Headers => _headerPresets.TryGet(id) is not null,
                    _ => _fragmentPresets.TryGet(id) is not null,
                },
            CanonicalHeaderId = HprpHeaderPresetStore.CanonicalId,
            Sample = body.Sample
                ?? HprpStudioSamplePayloads.TryLoad(_pack.TemplatesRoot, package.Manifest.Id, package.Manifest.Variant)
                ?? _layers?.TryGetSample(RequestTenant(), package.Manifest.Id, package.Manifest.Variant),
        });
        // HEM-1074: binds that are not fields of the live schema (BE + computed) — warnings here; strict on publish.
        var schemaBinds = await SchemaBindReportAsync(package, cancellationToken);
        if (schemaBinds is not null)
            references.Warnings.AddRange(schemaBinds.Issues.Select(i => i.MessageTh));
        var schemaBindsDto = schemaBinds is null ? null : new
        {
            source = schemaBinds.Source,
            @checked = schemaBinds.Checked,
            unknown = schemaBinds.Issues.Select(i => new { element = i.Where, bind = i.Bind, status = i.Status.ToString(), message = i.Message, messageTh = i.MessageTh }).ToList(),
        };
        var errors = validation.Errors.Concat(references.Errors).ToList();
        if (errors.Count > 0)
            return BadRequest(new { errors, warnings = references.Warnings, schemaBinds = schemaBindsDto });

        var issues = await _guard.CheckAsync(body, package.Manifest.Id, package.Manifest.Variant, cancellationToken);
        if (issues.Count > 0)
            return LayoutProblem(issues);
        return Ok(new
        {
            valid = true,
            warnings = references.Warnings,
            references = references.References.Select(r => new { r.Kind, r.Id, r.ElementPath, r.Via }),
            checkedBinds = references.CheckedBinds,
            schemaBinds = schemaBindsDto,
        });
    }

    /// <summary>422 problem details naming each element/column (Studio shows <c>errors[].messageTh</c> next to Save).</summary>
    private ObjectResult LayoutProblem(IReadOnlyList<HprpLayoutIssue> issues)
    {
        var problem = new ProblemDetails
        {
            Type = "https://hemo-pdf/problems/layout-invalid",
            Title = "แม่แบบนี้ยังพิมพ์ไม่ได้ จึงยังไม่บันทึก",
            Status = StatusCodes.Status422UnprocessableEntity,
            Detail = string.Join(" ", issues.Select(i => i.MessageTh)),
            Instance = HttpContext?.Request.Path,
        };
        problem.Extensions["code"] = "layout-invalid";
        problem.Extensions["errors"] = issues;
        problem.Extensions["traceId"] = HttpContext?.TraceIdentifier;
        return new ObjectResult(problem)
        {
            StatusCode = StatusCodes.Status422UnprocessableEntity,
            ContentTypes = { "application/problem+json" },
        };
    }

    private static T Typed<T>(System.Text.Json.JsonElement raw)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<T>(raw.GetRawText(), HprpJson.Options)
                ?? throw new PdfGenerationBadRequestException("Body is required.");
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new PdfGenerationBadRequestException("Invalid preset JSON: " + ex.Message);
        }
    }

    /// <summary>Template DB on: the editor's library saves become shared-library revisions (create when new).</summary>
    private IActionResult LibrarySave(string kind, string id, System.Text.Json.JsonElement raw, Func<object?> reload)
    {
        var user = HprpStudioAuthorization.UserName(User);
        HprpLibraryRevision revision;
        try
        {
            revision = _library!.Exists(kind, id)
                ? _library.Save(kind, id, new HprpLibrarySaveRequest { Content = raw }, user)
                : _library.Create(new HprpLibraryCreateRequest
                {
                    Kind = kind,
                    Id = id,
                    DisplayName = raw.TryGetProperty("displayName", out var dn) && dn.ValueKind == System.Text.Json.JsonValueKind.String ? dn.GetString() : null,
                    Content = raw,
                }, user);
        }
        catch (HprpLibraryConflictException ex)
        {
            return Conflict(new { error = ex.Message });
        }

        return Ok(new
        {
            preset = reload(),
            outputPath = $"library (DB) {kind}/{revision.ItemId} r{revision.Revision}",
            revision = HprpLibraryController.RevisionDto(revision),
        });
    }

    /// <summary>Template DB on: delete = archive (soft delete; templates that use it keep rendering).</summary>
    private IActionResult LibraryArchive(string kind, string id)
    {
        try
        {
            var revision = _library!.Archive(kind, id, HprpStudioAuthorization.UserName(User), "deleted from the editor library");
            return Ok(new
            {
                id = revision.ItemId,
                archived = true,
                deletedPath = (string?)null,
                fellBackToSeed = false,
                message = $"Archived {kind}/{revision.ItemId} (r{revision.Revision}). Restore it from Studio home → คลัง.",
                revision = HprpLibraryController.RevisionDto(revision),
            });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message, id });
        }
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

/// <summary>HEM-1074: draft metadata (content is returned separately as <c>package</c>).</summary>
public sealed class HprpDraftDto
{
    public long Id { get; init; }
    public required string TemplateId { get; init; }
    public required string Variant { get; init; }
    public string? TenantCode { get; init; }
    public required string Scope { get; init; }
    public required string Action { get; init; }
    public string? Note { get; init; }
    public required string CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }

    public static HprpDraftDto From(HprpTemplateDraft draft) => new()
    {
        Id = draft.Id,
        TemplateId = draft.TemplateId,
        Variant = draft.Variant,
        TenantCode = draft.TenantCode.Length == 0 ? null : draft.TenantCode,
        Scope = draft.Key.Scope,
        Action = draft.Action,
        Note = draft.Note,
        CreatedBy = draft.CreatedBy,
        CreatedAt = draft.CreatedAt,
    };
}
