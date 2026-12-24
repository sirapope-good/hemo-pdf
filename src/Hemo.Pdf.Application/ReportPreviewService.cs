using Hemo.Pdf.Core.Abstractions;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Models;
using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Core.Models.Preview;
using Hemo.Pdf.Layouts.Clinical;
using Hemo.Pdf.Sections.Preview;

namespace Hemo.Pdf.Application;

public sealed class ReportPreviewService : IReportPreviewService
{
    private readonly IBrandingResolver _brandingResolver;
    private readonly IReportSignatureResolver _signatureResolver;
    private readonly IReportPreviewRendererFactory _rendererFactory;
    private readonly ReportRequestPipeline _requestPipeline;
    private readonly IHprpTemplateStore _templates;

    public ReportPreviewService(
        IBrandingResolver brandingResolver,
        IReportSignatureResolver signatureResolver,
        IReportPreviewRendererFactory rendererFactory,
        ReportRequestPipeline requestPipeline,
        IHprpTemplateStore templates)
    {
        _brandingResolver = brandingResolver;
        _signatureResolver = signatureResolver;
        _rendererFactory = rendererFactory;
        _requestPipeline = requestPipeline;
        _templates = templates;
    }

    public Task<ReportDocument> PreviewAsync(GeneratePdfRequest request, CancellationToken cancellationToken) =>
        PdfPrintFailures.GuardAsync(request, _templates, () => PreviewCoreAsync(request, cancellationToken));

    private async Task<ReportDocument> PreviewCoreAsync(GeneratePdfRequest request, CancellationToken cancellationToken)
    {
        // Preview must not enforce fully-signed — drafts should still render.
        request = await _requestPipeline.PrepareAsync(request, cancellationToken);

        var layoutProfile = HemosheetLayoutProfileReader.ReadLayoutProfile(request.Data) ?? "Default";

        // Dense QuestPDF forms (clinical-01 Hct/EPO, clinical-03 hemosheet) have no DOM planner mirror.
        if (UsesPdfFormPreview(request, layoutProfile))
        {
            return BuildHemosheetFormPdfModeDocument(request, layoutProfile);
        }

        var context = await ReportPipeline.BuildContextAsync(
            request,
            _brandingResolver,
            _signatureResolver,
            cancellationToken,
            _templates);

        var renderer = _rendererFactory.Create(request.ReportTemplateId);
        var document = await renderer.RenderPreviewAsync(context, cancellationToken);
        return WithPreviewMode(document, "dom", layoutProfile);
    }

    private bool UsesPdfFormPreview(GeneratePdfRequest request, string layoutProfileName)
    {
        if (ClinicalReportCatalog.UsesDensePdfPreview(request.ReportTemplateId))
            return true;

        if (UsesCanvasPackage(request))
            return true;

        return UsesHemosheetFormPdfPreview(request, layoutProfileName);
    }

    /// <summary>
    /// Designer / absolute packages compose straight to QuestPDF pages (DesignerCanvasViewModel /
    /// AbsoluteCanvasViewModel); the DOM preview composers only understand HprpBoundViewModel.
    /// QA HEM-1074 round 1: clinical-10 Patient Data (designer) hit the DOM path and failed with
    /// InvalidCastException → 500 "ไม่สามารถดึงข้อมูลรายงานจาก server ได้".
    /// </summary>
    private bool UsesCanvasPackage(GeneratePdfRequest request)
    {
        if (ClinicalReportCatalog.IsHemodialysisRecord(request.ReportTemplateId))
            return false; // clinical-03 variants: see UsesHemosheetFormPdfPreview.

        var package = _templates.TryGetCached(
            request.TenantCode,
            ClinicalReportCatalog.ResolveEngineTemplateId(request.ReportTemplateId));
        return package is not null
            && (HprpLayoutModes.IsDesigner(package.Manifest) || HprpLayoutModes.IsAbsolute(package.Manifest));
    }

    private bool UsesHemosheetFormPdfPreview(GeneratePdfRequest request, string layoutProfileName)
    {
        if (!ClinicalReportCatalog.IsHemodialysisRecord(request.ReportTemplateId))
            return false;

        if (!Enum.TryParse(layoutProfileName, ignoreCase: true, out HemosheetLayoutProfile profile))
            profile = HemosheetLayoutProfile.Default;

        var manifest = _templates.TryGetCached(
            request.TenantCode,
            request.ReportTemplateId,
            HemosheetVariantResolver.Resolve(
                _templates,
                request.TenantCode,
                request.ReportTemplateId,
                profile,
                HemosheetLayoutProfileReader.ReadPdfLayoutVariant(request.Data)))?.Manifest;

        // Designer variants (incl. rama-designer on the Rama block planner) have no DOM mirror.
        return ClinicalReportLayoutResolver.UsesDenseForm(request.ReportTemplateId, profile, manifest)
            || HprpLayoutModes.IsDesigner(manifest);
    }

    private static ReportDocument BuildHemosheetFormPdfModeDocument(GeneratePdfRequest request, string layoutProfile)
    {
        var title = ResolveDisplayName(request.ReportTemplateId);

        return new ReportDocument
        {
            Meta = new ReportDocumentMeta
            {
                TemplateId = request.ReportTemplateId,
                Title = title,
                PageSize = "A4",
                GeneratedAt = DateTime.UtcNow.ToString("o"),
                PreviewMode = "pdf",
                LayoutProfile = layoutProfile,
            },
            Branding = new ReportBranding(),
            Header = new ReportHeaderBlock(),
            Pages = [],
            Footer = new ReportFooterBlock(),
        };
    }

    private static string ResolveDisplayName(string reportTemplateId)
    {
        if (ClinicalReportCatalog.TryGetDefinition(reportTemplateId, out var clinical))
            return clinical!.DisplayName;

        if (string.Equals(
                reportTemplateId,
                ReportDataFetchRegistry.MedicinePreparationRound,
                StringComparison.OrdinalIgnoreCase))
        {
            return "Medicine Preparation";
        }

        return reportTemplateId;
    }

    private static ReportDocument WithPreviewMode(ReportDocument document, string previewMode, string? layoutProfile)
    {
        return new ReportDocument
        {
            Meta = new ReportDocumentMeta
            {
                TemplateId = document.Meta.TemplateId,
                Title = document.Meta.Title,
                PageSize = document.Meta.PageSize,
                GeneratedAt = document.Meta.GeneratedAt,
                PreviewMode = previewMode,
                LayoutProfile = layoutProfile ?? document.Meta.LayoutProfile,
            },
            Branding = document.Branding,
            Header = document.Header,
            Pages = document.Pages,
            Footer = document.Footer,
        };
    }
}
