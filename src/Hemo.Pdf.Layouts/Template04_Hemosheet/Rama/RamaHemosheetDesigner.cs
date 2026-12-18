using System.Text.Json;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Layouts.Hprp;
using QuestPDF.Fluent;

namespace Hemo.Pdf.Layouts.Template04_Hemosheet.Rama;

/// <summary>
/// HEM-1074 Rama variant (option A, like default-designer / thaiur-designer): the Rama block
/// planner sections exposed as designer dense widgets (<c>hemosheet-rama.*</c>). Each widget
/// prints the same planner section(s) with the same <c>when</c> rules as the C# <c>rama</c>
/// variant; the designer decides order, omission and the repeating header / footer bands.
/// </summary>
public static class RamaHemosheetDesigner
{
    /// <summary>Package layoutKind of the Rama variants (block planner).</summary>
    public const string LayoutKind = "UniquePlanner";

    /// <summary>
    /// Section rules of the C# <c>rama</c> variant (<c>variants/rama/layout.json</c> "sections";
    /// a test keeps both in sync).
    /// </summary>
    internal const string BaselineSectionsJson = """
    [
      { "widget": "hemosheet.sub-header-bar", "when": "data:hasSubHeader" },
      { "widget": "hemosheet.patient" },
      { "widget": "hemosheet.session-meta" },
      { "widget": "hemosheet.predialysis" },
      { "widget": "hemosheet.vascular-access", "when": "feature:showAvPanel", "variant": "av-fistula" },
      { "widget": "hemosheet.vascular-access", "when": ["feature:showCathPanel", "not-feature:showAvPanel"], "variant": "perm-cath" },
      { "widget": "hemosheet.assessment-pre-re", "when": "data:hasAssessmentPreOrRe" },
      { "widget": "hemosheet.assessment-post", "when": "data:hasPostAssessmentBody" },
      { "widget": "hemosheet.nursing-care-plan", "when": "data:hasNursingCarePlan" },
      { "widget": "hemosheet.assessment-other", "when": "data:hasOtherAssessmentBody" },
      { "widget": "hemosheet.labs", "when": "data:hasLabData" },
      {
        "widget": "hemosheet.dialysis-records",
        "columns": ["เวลา", "BP", "HR", "RR", "BFR", "VP", "TMP", "DC", "NSS", "UF Rate", "Total", "หมายเหตุ"],
        "columnsWhen": {
          "feature:showHdfColumns": ["เวลา", "BP", "HR", "RR", "BFR", "VP", "Substitute total", "Substitute rate", "TMP", "DC", "NSS", "UF Rate", "Total", "หมายเหตุ"]
        },
        "fixedLinesFrom": "dialysis"
      },
      { "widget": "hemosheet.uf-summary" },
      { "widget": "hemosheet.nurse-records", "fixedLinesFrom": "nurse" },
      { "widget": "hemosheet.doctor-records", "fixedLinesFrom": "doctor" },
      { "widget": "hemosheet.medicine-records", "fixedLinesFrom": "medicine" },
      { "widget": "hemosheet.progress-notes", "when": "or:feature:showProgressNote,data:hasProgressNotes", "fixedLinesFrom": "progressNote" },
      { "widget": "hemosheet.footer-checklists", "when": "data:hasFooterChecklists" },
      { "widget": "hemosheet.pre-post-hd-notes" },
      { "widget": "hemosheet.post-vitals" },
      { "widget": "hemosheet.avf-assessment" },
      { "widget": "hemosheet.consent", "when": "feature:showConsentBlock" }
    ]
    """;

    /// <summary>Dialysis column keys the Rama mapper knows (HD order + the two HDF substitute keys).</summary>
    public static readonly IReadOnlyList<string> DialysisColumnKeys =
    [
        "เวลา", "BP", "HR", "RR", "BFR", "VP", "Substitute total", "Substitute rate",
        "TMP", "DC", "NSS", "UF Rate", "Total", "หมายเหตุ",
    ];

    private static readonly string[] SubstituteKeys = ["Substitute total", "Substitute rate"];

    private static readonly IReadOnlyList<HprpSectionNode> Baseline =
        JsonSerializer.Deserialize<List<HprpSectionNode>>(BaselineSectionsJson)!;

    /// <summary>Rama baseline section rules (read-only).</summary>
    public static IReadOnlyList<HprpSectionNode> BaselineSections => Baseline;

    public static bool Owns(string? widget) =>
        !string.IsNullOrWhiteSpace(widget)
        && HprpWidgetIds.HemosheetRamaFormWidgets.Contains(widget.Trim(), StringComparer.OrdinalIgnoreCase);

    public static bool IsPageHeader(string? widget) => Is(widget, HprpWidgetIds.HemosheetRamaPageHeader);

    public static bool IsPageFooter(string? widget) => Is(widget, HprpWidgetIds.HemosheetRamaPageFooter);

    /// <summary>True for a clinical-03 designer package of the Rama block planner.</summary>
    public static bool IsRamaDesignerPackage(HprpPackage? package) =>
        package is not null
        && HprpLayoutModes.IsDesigner(package.Manifest)
        && string.Equals(package.Manifest.LayoutKind?.Trim(), LayoutKind, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Planner section rules behind a Rama widget (vascular-access has two: AV fistula / perm
    /// cath). The dialysis element may override the column keys with <c>columnHeaders</c>.
    /// </summary>
    public static IReadOnlyList<HprpSectionNode> NodesFor(HprpDesignerElement element)
    {
        var widget = element.Widget?.Trim();
        if (!Owns(widget) || IsPageHeader(widget) || IsPageFooter(widget))
            return [];

        var plannerWidget = "hemosheet." + widget![HprpWidgetIds.HemosheetRamaPrefix.Length..].ToLowerInvariant();
        var nodes = Baseline
            .Where(s => string.Equals(s.Widget, plannerWidget, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (element.ColumnHeaders is { Count: > 0 } custom
            && string.Equals(plannerWidget, HprpWidgetIds.HemosheetDialysisRecords, StringComparison.OrdinalIgnoreCase))
        {
            var keys = DialysisKeys(custom);
            if (keys is not null)
                nodes = nodes.Select(n => WithColumns(n, keys.Value.Hd, keys.Value.Hdf)).ToList();
        }

        return nodes;
    }

    /// <summary>
    /// Planner sections an element prints for this record (the same <c>when</c> evaluation as the
    /// C# rama variant). Consent stays Rama-only, as in the block planner.
    /// </summary>
    public static IReadOnlyList<HemosheetSectionPlan> PlansFor(HprpDesignerElement element, HemosheetReportViewModel vm)
    {
        var nodes = NodesFor(element);
        if (nodes.Count == 0)
            return [];

        var plans = HprpHemosheetPlanInterpreter.Interpret(new HprpLayout { Sections = nodes }, vm);
        return plans
            .Where(p => p.SectionId != HemosheetSectionId.Consent
                || vm.LayoutContext.LayoutProfile == HemosheetLayoutProfile.Rama)
            .ToList();
    }

    /// <summary>
    /// <c>columnHeaders</c> of the Rama dialysis element are column keys (the Rama mapper fills a
    /// column by its key): unknown keys are dropped; the HDF list inserts the two substitute keys
    /// after VP (or before TMP / at the end) when the author left them out. Null when nothing is left.
    /// </summary>
    public static (IReadOnlyList<string> Hd, IReadOnlyList<string> Hdf)? DialysisKeys(IReadOnlyList<string> custom)
    {
        var known = custom
            .Select(c => (c ?? "").Trim())
            .Select(c => DialysisColumnKeys.FirstOrDefault(k => string.Equals(k, c, StringComparison.OrdinalIgnoreCase)))
            .Where(k => k is not null)
            .Select(k => k!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var hd = known.Where(k => !SubstituteKeys.Contains(k, StringComparer.Ordinal)).ToList();
        if (hd.Count == 0)
            return null;

        var hdf = known.ToList();
        var missing = SubstituteKeys.Where(k => !hdf.Contains(k, StringComparer.Ordinal)).ToList();
        if (missing.Count > 0)
        {
            var at = hdf.IndexOf("VP");
            at = at >= 0 ? at + 1 : hdf.IndexOf("TMP");
            if (at < 0)
                at = hdf.Count;
            hdf.InsertRange(at, missing);
        }

        return (hd, hdf);
    }

    private static HprpSectionNode WithColumns(HprpSectionNode node, IReadOnlyList<string> hd, IReadOnlyList<string> hdf) =>
        new()
        {
            Widget = node.Widget,
            When = node.When,
            Variant = node.Variant,
            Columns = hd,
            ColumnsWhen = new Dictionary<string, string[]> { ["feature:showHdfColumns"] = hdf.ToArray() },
            FixedLinesFrom = node.FixedLinesFrom,
            Chrome = node.Chrome,
        };

    private static bool Is(string? widget, string id) =>
        string.Equals(widget?.Trim(), id, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when any element in the package still uses a legacy dense <c>hemosheet-rama.*</c> widget.</summary>
    public static bool HasDenseRamaWidgets(HprpPackage? package) =>
        package?.Layout.Elements.Any(HasDenseRamaWidget) == true;

    private static bool HasDenseRamaWidget(HprpDesignerElement e) =>
        (string.Equals(e.Type, HprpDesignerElementTypes.Dense, StringComparison.OrdinalIgnoreCase) && Owns(e.Widget))
        || (e.Children is { Count: > 0 } kids && kids.Any(HasDenseRamaWidget));

    /// <summary>Native element-based <see cref="HemosheetDesignerFormSpec"/> for <c>rama-designer</c>.</summary>
    internal static readonly HemosheetDesignerFormSpec DesignerSpec = new RamaFormSpec();

    private sealed class RamaFormSpec : HemosheetDesignerFormSpec
    {
        public override string DialysisWidget => HprpWidgetIds.HemosheetRamaDialysis;
        public override float RowHeightMm => 5.0f;
        public override float PageMarginMm => 4f;
        public override QuestPDF.Infrastructure.TextStyle BaseText =>
            Default.DefaultHemosheetForm.DesignerSpec.BaseText;

        public override bool Owns(string? widget) => RamaHemosheetDesigner.Owns(widget);

        public override float EstimateMm(string widget, HemosheetReportViewModel vm) => 12f;

        public override int BudgetDialysisRows(HemosheetReportViewModel vm, float aboveMm, float belowMm)
        {
            var fixedLines = vm.LayoutContext.ReportSettings.FixedLines.Dialysis > 0 ? vm.LayoutContext.ReportSettings.FixedLines.Dialysis : 10;
            return Math.Max(vm.DialysisRecords.Count, fixedLines);
        }

        public override int PaintedRows(HemosheetReportViewModel vm, int budget) =>
            Math.Max(vm.DialysisRecords.Count, Math.Max(1, budget));

        public override void ComposeDialysis(QuestPDF.Infrastructure.IContainer c, HemosheetReportViewModel vm, int rows, IReadOnlyList<string>? headers) { }

        public override void ComposeSection(QuestPDF.Infrastructure.IContainer c, string widget, HemosheetReportViewModel vm) { }
    }
}
