using Hemo.Pdf.Core.Abstractions;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Context;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Models;
using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Layouts.Base;
using Hemo.Pdf.Layouts.Clinical;
using Hemo.Pdf.Layouts.Hemosheet;
using Hemo.Pdf.Layouts.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Layouts.Designer;
using Hemo.Pdf.Layouts.Template04_Hemosheet.Default;
using Hemo.Pdf.Layouts.Template04_Hemosheet.Rama;
using Hemo.Pdf.Layouts.Template04_Hemosheet.ThaiUr;
using Hemo.Pdf.Rendering;
using Hemo.Pdf.Sections.Abstractions;
using Hemo.Pdf.Sections.Default;
using Hemo.Pdf.Sections.ThaiUr;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Layouts.Template04_Hemosheet;

public sealed class HemosheetComposer : BaseReportComposer<HemosheetReportViewModel>
{
    private readonly IHemosheetLayoutPlanner _planner;
    private readonly HemosheetSectionRendererRegistry _renderers;
    private readonly IHprpTemplateStore? _templates;
    private readonly ITenantContextAccessor? _tenant;
    private readonly IHprpTablePresetCatalog? _presets;
    private readonly IHprpHeaderPresetCatalog? _headerPresets;
    private readonly ThaiUrHemosheetForm _thaiUrForm = new();
    private readonly DefaultHemosheetForm _defaultForm = new();

    public HemosheetComposer(
        IHemosheetLayoutPlanner planner,
        HemosheetSectionRendererRegistry renderers,
        ISectionResolver<IReportHeaderSection> headerResolver,
        ISectionResolver<IReportFooterSection> footerResolver,
        IHprpTemplateStore? templates = null,
        ITenantContextAccessor? tenant = null,
        IHprpTablePresetCatalog? presets = null,
        IHprpHeaderPresetCatalog? headerPresets = null)
        : base(headerResolver, footerResolver)
    {
        _planner = planner;
        _renderers = renderers;
        _templates = templates;
        _tenant = tenant;
        _presets = presets;
        _headerPresets = headerPresets;
    }

    public override object Compose(object dataModel, PdfReportContext context)
    {
        var viewModel = (HemosheetReportViewModel)dataModel;
        var variant = HemosheetVariantResolver.Resolve(
            _templates,
            _tenant?.TenantCode ?? context.TenantCode,
            ClinicalReportCatalog.HemodialysisRecord,
            viewModel.LayoutContext.LayoutProfile,
            viewModel.LayoutContext.ReportSettings.PdfLayoutVariant);
        var package = context.LayoutPackage
            ?? _templates?.TryGetCached(
                _tenant?.TenantCode ?? context.TenantCode,
                ClinicalReportCatalog.HemodialysisRecord,
                variant);
        var kind = ClinicalReportLayoutResolver.Resolve(
            ClinicalReportCatalog.HemodialysisRecord,
            viewModel.LayoutContext.LayoutProfile,
            package?.Manifest);

        // Phase 5 option A: designer variants of the Default / ThaiUr forms (default-designer,
        // thaiur-designer) — same C# section widgets placed by the designer layout.
        // Non-designer packages keep the C# forms below.
        if (kind is ClinicalLayoutKind.DefaultForm or ClinicalLayoutKind.ThaiUrForm
            && package is not null
            && HprpLayoutModes.IsDesigner(package.Manifest))
        {
            DesignerCanvasViewModel CanvasVm() =>
                DesignerCanvasViewModel.FromPackage(
                    package,
                    // qe11: add the computed `thaiur` bind object (ThaiUR C# form values) for designer elements.
                    context.Data is System.Text.Json.JsonElement je
                        ? Hemo.Pdf.Sections.ThaiUr.ThaiUrDesignerFields.Enrich(je, viewModel)
                        : null,
                    package.GetLabels(package.Manifest.Language),
                    _presets?.LoadAll(),
                    _headerPresets?.LoadAll(),
                    boundModel: viewModel);

            return kind == ClinicalLayoutKind.ThaiUrForm
                ? _thaiUrForm.ComposeDesignerPage(viewModel, context, package, CanvasVm)
                : _defaultForm.ComposeDesignerPage(viewModel, context, package, CanvasVm);
        }

        // HEM-1074 Rama variant: native element-based rama-designer runs through HemosheetDesignerEngine;
        // legacy saved drafts that still contain dense hemosheet-rama.* widgets keep ComposeRamaDesigner fallback.
        if (kind == ClinicalLayoutKind.UniquePlanner && RamaHemosheetDesigner.IsRamaDesignerPackage(package))
        {
            if (RamaHemosheetDesigner.HasDenseRamaWidgets(package))
                return ComposeRamaDesigner(viewModel, context, package!);

            DesignerCanvasViewModel RamaCanvasVm() =>
                DesignerCanvasViewModel.FromPackage(
                    package!,
                    context.Data is System.Text.Json.JsonElement je
                        ? Hemo.Pdf.Sections.ThaiUr.ThaiUrDesignerFields.Enrich(je, viewModel)
                        : null,
                    package!.GetLabels(package.Manifest.Language),
                    _presets?.LoadAll(),
                    _headerPresets?.LoadAll(),
                    boundModel: viewModel);

            return HemosheetDesignerEngine.Compose(
                RamaHemosheetDesigner.DesignerSpec, viewModel, context, package!, RamaCanvasVm);
        }

        // ThaiUr → purple dense form; Default → CICM dense form; Rama → block planner.
        if (kind is ClinicalLayoutKind.ThaiUrForm or ClinicalLayoutKind.DefaultForm)
        {
            var fallback = kind == ClinicalLayoutKind.ThaiUrForm
                ? HprpPageFallback.Uniform(HemosheetThaiUrStyle.PageMarginMm)
                : HprpPageFallback.Uniform(HemosheetDefaultStyle.PageMarginMm);
            var page = HprpPageLayout.FromPackage(package, fallback);

            return HprpQuestPages.Create(
                page,
                header: null,
                content: c =>
                {
                    if (kind == ClinicalLayoutKind.ThaiUrForm)
                        _thaiUrForm.Compose(c, viewModel, context, package);
                    else
                        _defaultForm.Compose(c, viewModel, context, package);
                },
                footer: null);
        }

        return base.Compose(dataModel, context);
    }

    /// <summary>
    /// rama-designer: header / content / footer bands from the designer elements. Rama widgets
    /// print their planner sections (same renderers, same block spacing as the C# variant);
    /// <c>hemosheet-rama.page-header</c> / <c>.page-footer</c> print the report header / footer;
    /// any other designer element sits in the flow at its box height.
    /// </summary>
    private QuestLayout ComposeRamaDesigner(
        HemosheetReportViewModel viewModel,
        PdfReportContext context,
        HprpPackage package)
    {
        var data = context.Data is System.Text.Json.JsonElement je ? je : (System.Text.Json.JsonElement?)null;
        var page = HprpPageLayout.FromPackage(package, ReportPageFallback);
        var header = new List<HprpDesignerElement>();
        var content = new List<HprpDesignerElement>();
        var footer = new List<HprpDesignerElement>();
        foreach (var e in HprpDesignerOmit.FilterForFlow(package.Layout.Elements, data, viewModel))
        {
            var band = e.Band?.Trim().ToLowerInvariant();
            if (band is HprpDesignerBands.SuperHeader or HprpDesignerBands.Header)
                header.Add(e);
            else if (band is HprpDesignerBands.Footer or HprpDesignerBands.SuperFooter)
                footer.Add(e);
            else
                content.Add(e);
        }

        var canvas = new Lazy<DesignerCanvasViewModel>(() =>
            DesignerCanvasViewModel.FromPackage(
                package,
                data,
                package.GetLabels(package.Manifest.Language),
                _presets?.LoadAll(),
                _headerPresets?.LoadAll(),
                boundModel: viewModel));

        void Stack(IContainer c, IReadOnlyList<HprpDesignerElement> items, bool spaced) =>
            c.Column(col =>
            {
                if (spaced)
                    col.Spacing(PdfSectionMetrics.BlockSpacing);

                foreach (var e in items)
                {
                    if (RamaHemosheetDesigner.IsPageHeader(e.Widget))
                    {
                        col.Item().Element(x => ComposeReportHeader(x, viewModel, context));
                    }
                    else if (RamaHemosheetDesigner.IsPageFooter(e.Widget))
                    {
                        col.Item().Element(x => ComposeReportFooter(x, viewModel, context));
                    }
                    else if (RamaHemosheetDesigner.Owns(e.Widget))
                    {
                        foreach (var plan in RamaHemosheetDesigner.PlansFor(e, viewModel))
                            col.Item().Element(x => _renderers.ComposePdf(x, plan, viewModel, context));
                    }
                    else
                    {
                        IContainer box = col.Item().Height(Math.Max(1f, e.Box.HMm), Unit.Millimetre);
                        if (e.ManualWidth && e.Box.WMm > 0)
                            box = box.AlignLeft().Width(e.Box.WMm, Unit.Millimetre);
                        box.Element(x => DesignerPageComposer.ComposeFlowElement(x, e, canvas.Value, context));
                    }
                }
            });

        return HprpQuestPages.Create(
            page,
            header: header.Count > 0 ? c => Stack(c, header, spaced: false) : null,
            content: c => Stack(c, content, spaced: true),
            footer: footer.Count > 0 ? c => Stack(c, footer, spaced: false) : null);
    }

    private static bool IsRamaBottomPinSection(HemosheetSectionId id) =>
        id is HemosheetSectionId.FooterChecklists
            or HemosheetSectionId.PrePostHdNotes
            or HemosheetSectionId.PostVitals
            or HemosheetSectionId.AvfAssessment
            or HemosheetSectionId.Consent;

    protected override void ComposeContent(
        IContainer container,
        HemosheetReportViewModel viewModel,
        PdfReportContext context)
    {
        var plans = _planner.Plan(viewModel, context.LayoutPackage);
        var tailStart = -1;
        for (var i = 0; i < plans.Count; i++)
        {
            if (IsRamaBottomPinSection(plans[i].SectionId))
            {
                tailStart = i;
                break;
            }
        }

        container.Column(col =>
        {
            col.Spacing(PdfSectionMetrics.BlockSpacing);

            var headCount = tailStart >= 0 ? tailStart : plans.Count;
            for (var i = 0; i < headCount; i++)
            {
                var plan = plans[i];
                col.Item().Element(c => _renderers.ComposePdf(c, plan, viewModel, context));
            }

            if (tailStart >= 0)
            {
                col.Item().ExtendVertical().AlignBottom().Element(c =>
                    c.ShowEntire().Column(tail =>
                    {
                        tail.Spacing(PdfSectionMetrics.BlockSpacing);
                        for (var i = tailStart; i < plans.Count; i++)
                        {
                            var plan = plans[i];
                            tail.Item().Element(x => _renderers.ComposePdf(x, plan, viewModel, context));
                        }
                    }));
            }
        });
    }
}
