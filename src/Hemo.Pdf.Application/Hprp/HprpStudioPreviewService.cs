using System.Text.Json;
using Hemo.Pdf.Core.Abstractions;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Models;
using Hemo.Pdf.Core.Rendering;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Application.Hprp;

public sealed class HprpStudioPreviewRequest
{
    public required string TemplateId { get; init; }
    public string? Variant { get; init; }
    public HprpStudioPackageDto? Package { get; init; }
    public JsonElement Data { get; init; }

    /// <summary>
    /// When set, preview uses the same server-fetch path as <c>POST /api/pdf/generate</c>
    /// (real report-data), then applies the Studio package overlay — WYSIWYG with print.
    /// </summary>
    public string? EntityId { get; init; }

    /// <summary>Optional sample scenario id (e.g. <c>hdf</c> → sample.hdf.json). Ignored when EntityId is set.</summary>
    public string? SampleScenario { get; init; }

    /// <summary>
    /// Phase 6 (real-data preview): report-data parameters for <see cref="EntityId"/>
    /// (e.g. <c>year</c>, <c>month</c>, <c>medicineId</c>) — same keys as <c>/api/pdf/generate</c>.
    /// </summary>
    public Dictionary<string, object?>? Parameters { get; init; }
}

public sealed class HprpStudioPreviewService
{
    private readonly IBrandingResolver _branding;
    private readonly IReportSignatureResolver _signatures;
    private readonly IReportRendererFactory _renderers;
    private readonly IHprpTemplateStore _store;
    private readonly ITenantContextAccessor _tenant;
    private readonly ReportRequestPipeline _requestPipeline;
    private readonly string _templatesRoot;
    private readonly bool _serverFetch;
    private readonly Microsoft.Extensions.Logging.ILogger<HprpStudioPreviewService>? _logger;

    public HprpStudioPreviewService(
        IBrandingResolver branding,
        IReportSignatureResolver signatures,
        IReportRendererFactory renderers,
        IHprpTemplateStore store,
        ITenantContextAccessor tenant,
        ReportRequestPipeline requestPipeline,
        IOptions<HprpTemplateOptions> options,
        IOptions<HemoPdfOptions>? pdfOptions = null,
        Microsoft.Extensions.Logging.ILogger<HprpStudioPreviewService>? logger = null)
    {
        _serverFetch = pdfOptions?.Value.UseServerFetch ?? false;
        _logger = logger;
        _branding = branding;
        _signatures = signatures;
        _renderers = renderers;
        _store = store;
        _tenant = tenant;
        _requestPipeline = requestPipeline;
        _templatesRoot = HprpDiskPaths.ResolveExistingOrConfigured(options.Value.RootPath);
    }

    public async Task<byte[]> PreviewAsync(HprpStudioPreviewRequest request, CancellationToken cancellationToken) =>
        (await PreviewWithWarningsAsync(request, cancellationToken)).Pdf;

    /// <summary>
    /// Phase 4.6 (S7): same render as <see cref="PreviewAsync"/>, plus the cells the composers
    /// clamped ("…") or rows they could not show, so Studio can warn instead of failing silently.
    /// </summary>
    public async Task<HprpPreviewResult> PreviewWithWarningsAsync(HprpStudioPreviewRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.TemplateId))
            throw new PdfGenerationBadRequestException("templateId is required.");

        var tenant = _tenant.TenantCode;
        var templateId = request.TemplateId.Trim();

        HprpPackage? overlay;
        if (request.Package is not null)
        {
            overlay = request.Package.ToPackage();
            var validation = HprpValidator.Validate(overlay);
            if (!validation.IsValid)
                throw new PdfGenerationBadRequestException(string.Join(" ", validation.Errors));
        }
        else
        {
            overlay = _store.TryGetCached(tenant, templateId, request.Variant);
        }

        var variant = request.Variant ?? overlay?.Manifest.Variant;
        JsonElement previewData;

        if (!string.IsNullOrWhiteSpace(request.EntityId))
        {
            previewData = await FetchRealDataAsync(request, templateId, tenant, cancellationToken);
        }
        else if (IsObject(request.Data))
        {
            previewData = request.Data;
        }
        else
        {
            var sample = HprpStudioSamplePayloads.TryLoad(
                _templatesRoot,
                templateId,
                variant,
                request.SampleScenario);
            // Studio-created templates keep their sample in the DB revision (no sample.json on disk).
            if (sample is null && string.IsNullOrWhiteSpace(request.SampleScenario)
                && _store is Store.LayeredHprpTemplateStore layers)
                sample = layers.TryGetSample(tenant, templateId, variant);
            if (sample is null || !IsObject(sample.Value))
            {
                throw new PdfGenerationBadRequestException(
                    "No sample payload for this template. Add reports/{id}/sample.json or send data / entityId.");
            }

            previewData = sample.Value;
        }

        if (ClinicalReportCatalog.IsHemodialysisRecord(templateId))
        {
            previewData = HprpStudioSamplePayloads.ApplyHemosheetPreviewContext(
                previewData,
                overlay,
                variant);
        }

        var generate = new GeneratePdfRequest
        {
            ReportTemplateId = templateId,
            TenantCode = tenant,
            EntityId = string.IsNullOrWhiteSpace(request.EntityId) ? null : request.EntityId.Trim(),
            Data = previewData,
        };

        var context = await ReportPipeline.BuildContextAsync(
            generate,
            _branding,
            _signatures,
            cancellationToken,
            _store,
            overlay);

        var renderer = _renderers.Create(generate.ReportTemplateId);
        using var warnings = RenderWarnings.Begin();
        var pdf = await renderer.RenderReportAsync(context, cancellationToken);
        return new HprpPreviewResult(pdf, warnings.Items);
    }

    /// <summary>
    /// Phase 6 (canvas vs PDF overlay): the same render as <see cref="PreviewWithWarningsAsync"/>
    /// rasterised to PNG pages. Returns null when the template does not render through QuestPDF.
    /// </summary>
    public async Task<HprpPreviewImageResult?> PreviewImagesAsync(
        HprpStudioPreviewRequest request,
        int dpi,
        CancellationToken cancellationToken)
    {
        using var capture = PageImageCapture.Begin(dpi);
        var result = await PreviewWithWarningsAsync(request, cancellationToken);
        return capture.Pages is { Count: > 0 } pages
            ? new HprpPreviewImageResult(pages, capture.Dpi, result.Warnings)
            : null;
    }

    /// <summary>
    /// Phase 5 (S9): section boxes of a clinical-03 designer variant (<c>layoutMode: designer</c>)
    /// for the given package/data. Returns null when the template/variant is not a designer hemosheet.
    /// </summary>
    public async Task<IReadOnlyList<Hemo.Pdf.Layouts.Template04_Hemosheet.HemosheetDesignerSection>?> MeasureHemosheetDesignerAsync(
        HprpStudioPreviewRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.TemplateId)
            || !ClinicalReportCatalog.IsHemodialysisRecord(request.TemplateId.Trim()))
            return null;

        var tenant = _tenant.TenantCode;
        var templateId = request.TemplateId.Trim();
        var overlay = request.Package is not null
            ? request.Package.ToPackage()
            : _store.TryGetCached(tenant, templateId, request.Variant);
        if (overlay is null || !HprpLayoutModes.IsDesigner(overlay.Manifest))
            return null;

        var variant = request.Variant ?? overlay.Manifest.Variant;
        JsonElement data;
        if (!string.IsNullOrWhiteSpace(request.EntityId))
        {
            data = await FetchRealDataAsync(request, templateId, tenant, cancellationToken);
        }
        else if (IsObject(request.Data))
        {
            data = request.Data;
        }
        else
        {
            var sample = HprpStudioSamplePayloads.TryLoad(_templatesRoot, templateId, variant, request.SampleScenario);
            if (sample is null || !IsObject(sample.Value))
                throw new PdfGenerationBadRequestException("No sample payload for this template. Send data or entityId.");
            data = sample.Value;
        }

        data = HprpStudioSamplePayloads.ApplyHemosheetPreviewContext(data, overlay, variant);
        var vm = Hemo.Pdf.Layouts.Template04_Hemosheet.HemosheetDataProvider.Map(data);
        return Hemo.Pdf.Layouts.Template04_Hemosheet.HemosheetDesignerMeasure.Measure(overlay, vm, data);
    }

    /// <summary>
    /// Phase 6 (real-data preview). The data is fetched server-side for the request tenant only
    /// (X-Tenant-Code, validated by TenantMiddleware against tenant-bound tokens) with the caller's
    /// own token, exactly like print. Client <c>data</c> is ignored, nothing is cached as a sample,
    /// and only the rendered PDF goes back (Cache-Control: no-store on the endpoints).
    /// </summary>
    private async Task<JsonElement> FetchRealDataAsync(
        HprpStudioPreviewRequest request,
        string templateId,
        string tenant,
        CancellationToken cancellationToken)
    {
        if (!_serverFetch)
        {
            throw new PdfGenerationBadRequestException(
                "พรีวิวด้วยข้อมูลจริงต้องเปิด HemoPdf:UseServerFetch (Real-data preview needs server fetch; use sample data instead).");
        }

        var entityId = request.EntityId!.Trim();
        _logger?.LogInformation(
            "Studio real-data preview: tenant={Tenant} template={TemplateId} entity={EntityId} params={ParamKeys}",
            tenant,
            templateId,
            entityId,
            request.Parameters is null ? "" : string.Join(",", request.Parameters.Keys));

        var prepared = await _requestPipeline.PrepareAsync(
            new GeneratePdfRequest
            {
                ReportTemplateId = templateId,
                TenantCode = tenant,
                EntityId = entityId,
                Parameters = request.Parameters,
            },
            cancellationToken,
            enforceEnablement: false);
        return prepared.Data;
    }

    private static bool IsObject(JsonElement data) =>
        data.ValueKind == JsonValueKind.Object;
}

/// <summary>Phase 6: PNG pages of a preview render (canvas overlay).</summary>
public sealed record HprpPreviewImageResult(IReadOnlyList<byte[]> Pages, int Dpi, IReadOnlyList<RenderWarning> Warnings);

/// <summary>Preview PDF bytes plus the overflow warnings collected while rendering it.</summary>
public sealed record HprpPreviewResult(byte[] Pdf, IReadOnlyList<RenderWarning> Warnings);
