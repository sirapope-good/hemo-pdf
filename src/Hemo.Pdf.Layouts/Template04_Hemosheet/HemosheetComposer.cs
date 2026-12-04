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
using Hemo.Pdf.Layouts.Template04_Hemosheet.Default;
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
                    context.Data is System.Text.Json.JsonElement je ? je : null,
                    package.GetLabels(package.Manifest.Language),
                    _presets?.LoadAll(),
                    _headerPresets?.LoadAll(),
                    boundModel: viewModel);

            return kind == ClinicalLayoutKind.ThaiUrForm
                ? _thaiUrForm.ComposeDesignerPage(viewModel, context, package, CanvasVm)
                : _defaultForm.ComposeDesignerPage(viewModel, context, package, CanvasVm);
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

    protected override void ComposeContent(
        IContainer container,
        HemosheetReportViewModel viewModel,
        PdfReportContext context)
    {
        container.Column(col =>
        {
            col.Spacing(PdfSectionMetrics.BlockSpacing);

            foreach (var plan in _planner.Plan(viewModel, context.LayoutPackage))
            {
                col.Item().Element(c => _renderers.ComposePdf(c, plan, viewModel, context));
            }
        });
    }
}
