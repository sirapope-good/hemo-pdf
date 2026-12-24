using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Models;
using Hemo.Pdf.Core.Models.Clinical;
using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Layouts.Clinical.Clinical01_HctEpo;
using Hemo.Pdf.Layouts.Clinical.Clinical04_Prescription;
using Hemo.Pdf.Layouts.Clinical.Clinical05_ProgressNote;
using Hemo.Pdf.Layouts.Clinical.Clinical08_Consent;
using Hemo.Pdf.Sections.ThaiUr;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Layouts.Absolute;

/// <summary>
/// Dispatches absolute <c>type: dense</c> widgets to existing section composers.
/// Keeps dense pixels in one place while allowing freeform mm placement / chrome overrides.
/// </summary>
public static class AbsoluteDenseWidgetHost
{
    private const float MinMonthRowHeightMm = 12f;
    private const float LayoutSafetyMm = 1.5f;
    private const float MinSoapRowHeightMm = 8f;

    private static readonly HctEpoAnnualTableSection AnnualTable = new();
    private static readonly HctEpoCoPayCriteriaSection CoPayCriteria = new();
    private static readonly Clinical05SoapTableSection SoapTable = new();
    private static readonly Clinical04PrescriptionColumnsSection PrescriptionColumns = new();

    /// <summary>Clinical-01 dense widgets available on the absolute canvas (extend per template).</summary>
    public static readonly IReadOnlySet<string> Clinical01WidgetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        HprpWidgetIds.ThaiUrHeader,
        HprpWidgetIds.ClinicalHctEpoAnnualTable,
        HprpWidgetIds.ClinicalHctEpoCopay,
    };

    /// <summary>Clinical-05 Progress note (SOAP + checklist) dense widgets.</summary>
    public static readonly IReadOnlySet<string> Clinical05WidgetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        HprpWidgetIds.ThaiUrHeader,
        HprpWidgetIds.ClinicalSoapTable,
        HprpWidgetIds.ClinicalChecklistPatient,
        HprpWidgetIds.ClinicalChecklistGrid,
        HprpWidgetIds.ClinicalChecklistTextNotes,
    };

    /// <summary>Clinical-04 Hemodialysis Prescription dense widgets.</summary>
    public static readonly IReadOnlySet<string> Clinical04WidgetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        HprpWidgetIds.ThaiUrHeader,
        HprpWidgetIds.ClinicalPrescriptionColumns,
    };

    /// <summary>Clinical-08/09 consent dense widgets.</summary>
    public static readonly IReadOnlySet<string> Clinical08WidgetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        HprpWidgetIds.ThaiUrHeader,
        HprpWidgetIds.ClinicalConsentNarrative,
    };

    public static bool TryCompose(
        IContainer container,
        HprpAbsoluteWidget widget,
        AbsoluteCanvasViewModel canvas)
    {
        var widgetId = widget.ResolveDenseWidgetId();
        if (string.IsNullOrWhiteSpace(widgetId))
            return false;

        var node = widget.ToLayoutNode();
        var labels = canvas.Labels;

        if (string.Equals(widgetId, HprpWidgetIds.ThaiUrHeader, StringComparison.OrdinalIgnoreCase))
            return TryComposeHeader(container, canvas);

        if (string.Equals(widgetId, HprpWidgetIds.ClinicalHctEpoAnnualTable, StringComparison.OrdinalIgnoreCase))
            return TryComposeAnnualTable(container, canvas, widget, node, labels);

        if (string.Equals(widgetId, HprpWidgetIds.ClinicalHctEpoCopay, StringComparison.OrdinalIgnoreCase))
            return TryComposeCopay(container, canvas, node, labels);

        if (string.Equals(widgetId, HprpWidgetIds.ClinicalSoapTable, StringComparison.OrdinalIgnoreCase))
            return TryComposeSoapTable(container, canvas, widget, node, labels);

        if (string.Equals(widgetId, HprpWidgetIds.ClinicalChecklistPatient, StringComparison.OrdinalIgnoreCase))
            return TryComposeChecklistPatient(container, canvas);

        if (string.Equals(widgetId, HprpWidgetIds.ClinicalChecklistGrid, StringComparison.OrdinalIgnoreCase))
            return TryComposeChecklistGrid(container, canvas);

        if (string.Equals(widgetId, HprpWidgetIds.ClinicalChecklistTextNotes, StringComparison.OrdinalIgnoreCase))
            return TryComposeChecklistTextNotes(container, canvas);

        if (string.Equals(widgetId, HprpWidgetIds.ClinicalConsentNarrative, StringComparison.OrdinalIgnoreCase))
            return TryComposeConsentNarrative(container, canvas, widget);

        if (string.Equals(widgetId, HprpWidgetIds.ClinicalPrescriptionColumns, StringComparison.OrdinalIgnoreCase))
            return TryComposePrescriptionColumns(container, canvas, widget, node, labels);

        return false;
    }

    private static bool TryComposeHeader(IContainer container, AbsoluteCanvasViewModel canvas)
    {
        if (canvas.BoundModel is Clinical05ProgressNoteReportViewModel soap)
        {
            ThaiUrReportHeader.Compose(container, soap.Header, soap.Title);
            return true;
        }

        if (canvas.BoundModel is Clinical04PrescriptionReportViewModel prescription)
        {
            ThaiUrReportHeader.Compose(container, prescription.Header, prescription.Title);
            return true;
        }

        if (canvas.BoundModel is ConsentReportViewModel consent)
        {
            ThaiUrReportHeader.Compose(container, consent.Header, consent.Title);
            return true;
        }

        if (canvas.BoundModel is HctEpoReportViewModel hct)
        {
            ThaiUrReportHeader.Compose(container, hct.Header, hct.Title);
            return true;
        }

        if (canvas.BoundModel is HemosheetReportViewModel header)
        {
            ThaiUrReportHeader.Compose(container, header, canvas.Title);
            return true;
        }

        // Placeholder when sample / adapter not bound yet — still placeable for layout work.
        ThaiUrReportHeader.Compose(container, new HemosheetReportViewModel(), canvas.Title);
        return true;
    }

    private static bool TryComposeConsentNarrative(
        IContainer container,
        AbsoluteCanvasViewModel canvas,
        HprpAbsoluteWidget widget)
    {
        var vm = canvas.BoundModel as ConsentReportViewModel
            ?? new ConsentReportViewModel { Title = canvas.Title };
        ConsentReportComposer.ComposeDenseNarrative(container, vm, widget.Chrome?.ContentMode);
        return true;
    }

    private static bool TryComposePrescriptionColumns(
        IContainer container,
        AbsoluteCanvasViewModel canvas,
        HprpAbsoluteWidget widget,
        HprpLayoutNode node,
        IReadOnlyDictionary<string, string> labels)
    {
        var vm = canvas.BoundModel as Clinical04PrescriptionReportViewModel
            ?? new Clinical04PrescriptionReportViewModel { Title = canvas.Title };
        var heightMm = widget.HMm > 0 ? widget.HMm : 255f;
        PrescriptionColumns.Compose(container, vm, heightMm, labels, node);
        return true;
    }

    private static bool TryComposeAnnualTable(
        IContainer container,
        AbsoluteCanvasViewModel canvas,
        HprpAbsoluteWidget widget,
        HprpLayoutNode node,
        IReadOnlyDictionary<string, string> labels)
    {
        var vm = canvas.BoundModel as HctEpoReportViewModel
            ?? new HctEpoReportViewModel { Title = canvas.Title };

        var monthRowHeightMm = BudgetMonthRowHeightFromBoxMm(widget.HMm);
        AnnualTable.Compose(container, vm, monthRowHeightMm, labels, node);
        return true;
    }

    private static bool TryComposeCopay(
        IContainer container,
        AbsoluteCanvasViewModel canvas,
        HprpLayoutNode node,
        IReadOnlyDictionary<string, string> labels)
    {
        var criteria = canvas.BoundModel is HctEpoReportViewModel hct
            ? hct.CoPayCriteria
            : HctEpoCoPayCriteria.CreateDefault();

        CoPayCriteria.Compose(container, criteria, labels, node);
        return true;
    }

    private static bool TryComposeSoapTable(
        IContainer container,
        AbsoluteCanvasViewModel canvas,
        HprpAbsoluteWidget widget,
        HprpLayoutNode node,
        IReadOnlyDictionary<string, string> labels)
    {
        var vm = canvas.BoundModel as Clinical05ProgressNoteReportViewModel
            ?? new Clinical05ProgressNoteReportViewModel { Title = canvas.Title };

        var rowHeightMm = BudgetSoapRowHeightFromBoxMm(widget.HMm, node.Chrome);
        SoapTable.Compose(container, vm, rowHeightMm, labels, node);
        return true;
    }

    private static bool TryComposeChecklistPatient(IContainer container, AbsoluteCanvasViewModel canvas)
    {
        var vm = canvas.BoundModel as Clinical05ProgressNoteChecklistReportViewModel
            ?? new Clinical05ProgressNoteChecklistReportViewModel { Title = canvas.Title };
        Clinical05ChecklistSections.ComposePatientTable(container, vm);
        return true;
    }

    private static bool TryComposeChecklistGrid(IContainer container, AbsoluteCanvasViewModel canvas)
    {
        var vm = canvas.BoundModel as Clinical05ProgressNoteChecklistReportViewModel
            ?? new Clinical05ProgressNoteChecklistReportViewModel { Title = canvas.Title };
        Clinical05ChecklistSections.ComposeChecklistGridSection(container, vm);
        return true;
    }

    private static bool TryComposeChecklistTextNotes(IContainer container, AbsoluteCanvasViewModel canvas)
    {
        var vm = canvas.BoundModel as Clinical05ProgressNoteChecklistReportViewModel
            ?? new Clinical05ProgressNoteChecklistReportViewModel { Title = canvas.Title };
        Clinical05ChecklistSections.ComposeTextNotes(container, vm, allowPageBreak: false);
        return true;
    }

    /// <summary>
    /// Fit 12 month rows into the absolute box height (header bar + rows).
    /// Makes the annual table reusable at any placed size.
    /// </summary>
    public static float BudgetMonthRowHeightFromBoxMm(float boxHeightMm)
    {
        var availableForRowsMm = Math.Max(
            0f,
            boxHeightMm - HemosheetThaiUrStyle.HeaderBarHeightMm - LayoutSafetyMm);
        return Math.Max(availableForRowsMm / 12f, MinMonthRowHeightMm);
    }

    /// <summary>Fit ~2 SOAP session rows into the placed dense box height.</summary>
    public static float BudgetSoapRowHeightFromBoxMm(float boxHeightMm, HprpChrome? chrome)
    {
        var tableHeaderMm = HprpChrome.ResolveHeaderHeightMm(chrome, HemosheetThaiUrStyle.HeaderBarHeightMm);
        var availableForRowsMm = Math.Max(0f, boxHeightMm - tableHeaderMm - LayoutSafetyMm);
        return Math.Max(availableForRowsMm / Clinical05SoapTableSection.MinEmptyRows, MinSoapRowHeightMm);
    }
}
