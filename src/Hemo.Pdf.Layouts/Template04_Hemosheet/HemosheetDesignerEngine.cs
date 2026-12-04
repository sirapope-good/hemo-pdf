using System.Text.Json;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Context;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Core.Models;
using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Layouts.Designer;
using Hemo.Pdf.Layouts.Hprp;
using Hemo.Pdf.Rendering;
using Hemo.Pdf.Sections.Hemosheet;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Layouts.Template04_Hemosheet;

/// <summary>
/// Phase 5 (option A): one C# hemosheet form exposed as designer "dense" widgets. Each section of
/// the C# form is one widget; the designer layout decides order, omission and repeating bands.
/// </summary>
internal abstract class HemosheetDesignerFormSpec
{
    public abstract string DialysisWidget { get; }
    public abstract float RowHeightMm { get; }
    public abstract float PageMarginMm { get; }
    public abstract TextStyle BaseText { get; }

    /// <summary>True when <paramref name="widget"/> is one of this form's section widgets.</summary>
    public abstract bool Owns(string? widget);

    /// <summary>Estimated printed height (mm) of a section widget; the dialysis widget returns 0.</summary>
    public abstract float EstimateMm(string widget, HemosheetReportViewModel vm);

    /// <summary>C# row budget with "above" / "below" from the surrounding designer elements.</summary>
    public abstract int BudgetDialysisRows(HemosheetReportViewModel vm, float aboveMm, float belowMm);

    /// <summary>
    /// Budget-only slack inside <see cref="EstimateMm"/> (not printed height); subtracted when
    /// measuring section boxes.
    /// </summary>
    public virtual float BudgetSlackMm(string widget) => 0f;

    /// <summary>Rows actually painted for a budget (ThaiUr never drops real records).</summary>
    public virtual int PaintedRows(HemosheetReportViewModel vm, int budget) => budget;

    public abstract void ComposeDialysis(IContainer c, HemosheetReportViewModel vm, int rows, IReadOnlyList<string>? headers);

    public abstract void ComposeSection(IContainer c, string widget, HemosheetReportViewModel vm);
}

/// <summary>One designer element in print order with its estimated height (mm).</summary>
internal sealed record DesignerItem(HprpDesignerElement Element, string? Widget, float EstimateMm);

internal sealed class DesignerPlan
{
    public List<DesignerItem> Header { get; } = [];
    public List<DesignerItem> Content { get; } = [];
    public List<DesignerItem> Footer { get; } = [];

    /// <summary>Dialysis rows painted (after <see cref="HemosheetDesignerFormSpec.PaintedRows"/>).</summary>
    public int DialysisRows { get; set; }
}

internal static class HemosheetDesignerEngine
{
    private const float PageHeightMm = 297f;

    /// <summary>
    /// The designer variant prints the same C# sections as the C# form, stacked in the designer's
    /// element order. Hidden / omitted elements drop out, other designer elements (box-text,
    /// narrative, field-row, …) sit between sections at their box height, and the dialysis table
    /// still absorbs the leftover page height. Header / footer bands repeat on every page.
    /// </summary>
    public static QuestLayout Compose(
        HemosheetDesignerFormSpec spec,
        HemosheetReportViewModel vm,
        PdfReportContext context,
        HprpPackage package,
        Func<DesignerCanvasViewModel> designerVm)
    {
        var page = HprpPageLayout.FromPackage(package, HprpPageFallback.Uniform(spec.PageMarginMm));
        var plan = Plan(spec, package, vm, context.Data is JsonElement je ? je : null);
        var lazyVm = new Lazy<DesignerCanvasViewModel>(designerVm);

        void Stack(IContainer c, IReadOnlyList<DesignerItem> items) =>
            c.DefaultTextStyle(spec.BaseText).Column(col =>
            {
                foreach (var item in items)
                    col.Item().Element(x => ComposeItem(spec, x, item, vm, package, plan.DialysisRows, lazyVm, context));
            });

        return HprpQuestPages.Create(
            page,
            header: plan.Header.Count > 0 ? c => Stack(c, plan.Header) : null,
            content: c => Stack(c, plan.Content),
            footer: plan.Footer.Count > 0 ? c => Stack(c, plan.Footer) : null);
    }

    /// <summary>
    /// Element order, visibility and per-section height estimates; the dialysis row budget uses the
    /// C# arithmetic with "above" / "below" taken from the elements around the dialysis widget
    /// (repeating header / footer bands count on page 1).
    /// </summary>
    public static DesignerPlan Plan(
        HemosheetDesignerFormSpec spec,
        HprpPackage package,
        HemosheetReportViewModel vm,
        JsonElement? data)
    {
        var plan = new DesignerPlan();
        var elements = HprpDesignerOmit.FilterForFlow(package.Layout.Elements, data, vm);
        foreach (var e in elements)
        {
            var widget = string.Equals(e.Type, HprpDesignerElementTypes.Dense, StringComparison.OrdinalIgnoreCase)
                ? e.Widget?.Trim()
                : null;
            var estimate = widget is not null && spec.Owns(widget)
                ? spec.EstimateMm(widget, vm)
                : Math.Max(1f, e.Box.HMm);
            var item = new DesignerItem(e, widget, estimate);
            var band = e.Band?.Trim().ToLowerInvariant();
            if (band is HprpDesignerBands.SuperHeader or HprpDesignerBands.Header)
                plan.Header.Add(item);
            else if (band is HprpDesignerBands.Footer or HprpDesignerBands.SuperFooter)
                plan.Footer.Add(item);
            else
                plan.Content.Add(item);
        }

        var dialysisAt = plan.Content.FindIndex(i => Is(i.Widget, spec.DialysisWidget));
        if (dialysisAt >= 0)
        {
            var above = plan.Header.Sum(i => i.EstimateMm) + plan.Content.Take(dialysisAt).Sum(i => i.EstimateMm);
            var below = plan.Footer.Sum(i => i.EstimateMm) + plan.Content.Skip(dialysisAt + 1).Sum(i => i.EstimateMm);
            plan.DialysisRows = spec.PaintedRows(vm, spec.BudgetDialysisRows(vm, above, below));
            var d = plan.Content[dialysisAt];
            var headerMm = HemosheetDialysisColumns.HeaderHeightMm(HemosheetDialysisColumns.ShowHdf(vm), spec.RowHeightMm);
            plan.Content[dialysisAt] = d with { EstimateMm = headerMm + plan.DialysisRows * spec.RowHeightMm };
        }

        return plan;
    }

    /// <summary>
    /// Section boxes (page, y, height in mm from the page top) from the same plan the composer
    /// prints. Used by Studio (S9 canvas blocks) and the parity checks; it is an estimate — content
    /// QuestPDF moves to a new page is modelled as whole-block moves, the dialysis table as a row
    /// split with a repeated header.
    /// </summary>
    public static IReadOnlyList<HemosheetDesignerSection> Measure(
        HemosheetDesignerFormSpec spec,
        HprpPackage package,
        HemosheetReportViewModel vm,
        JsonElement? data)
    {
        var page = HprpPageLayout.FromPackage(package, HprpPageFallback.Uniform(spec.PageMarginMm));
        var plan = Plan(spec, package, vm, data);
        Unslack(plan.Header);
        Unslack(plan.Content);
        Unslack(plan.Footer);
        var rh = spec.RowHeightMm;
        var list = new List<HemosheetDesignerSection>();
        var headerMm = plan.Header.Sum(i => i.EstimateMm);
        var footerMm = plan.Footer.Sum(i => i.EstimateMm);
        var contentTop = page.Top + headerMm;
        var contentBottom = PageHeightMm - page.Bottom - footerMm;
        var pageNo = 1;
        var y = contentTop;

        void Bands(int p)
        {
            var hy = page.Top;
            foreach (var i in plan.Header)
            {
                list.Add(Section(i, p, hy, i.EstimateMm));
                hy += i.EstimateMm;
            }

            var fy = contentBottom;
            foreach (var i in plan.Footer)
            {
                list.Add(Section(i, p, fy, i.EstimateMm));
                fy += i.EstimateMm;
            }
        }

        void Unslack(List<DesignerItem> items)
        {
            for (var i = 0; i < items.Count; i++)
            {
                var w = items[i].Widget;
                if (w is not null && spec.Owns(w) && spec.BudgetSlackMm(w) > 0)
                    items[i] = items[i] with { EstimateMm = Math.Max(1f, items[i].EstimateMm - spec.BudgetSlackMm(w)) };
            }
        }

        void NextPage()
        {
            pageNo++;
            Bands(pageNo);
            y = contentTop;
        }

        Bands(pageNo);
        foreach (var item in plan.Content)
        {
            var h = item.EstimateMm;
            if (y + h <= contentBottom + 0.01f)
            {
                list.Add(Section(item, pageNo, y, h));
                y += h;
                continue;
            }

            if (Is(item.Widget, spec.DialysisWidget))
            {
                var tableHeaderMm = Math.Max(0f, h - plan.DialysisRows * rh);
                var rowsLeft = plan.DialysisRows;
                while (rowsLeft > 0)
                {
                    var fit = (int)Math.Floor((contentBottom - y - tableHeaderMm) / rh);
                    if (fit < 1 && y > contentTop)
                    {
                        NextPage();
                        continue;
                    }

                    fit = Math.Clamp(fit, 1, rowsLeft);
                    var part = tableHeaderMm + fit * rh;
                    list.Add(Section(item, pageNo, y, part));
                    y += part;
                    rowsLeft -= fit;
                    if (rowsLeft > 0)
                        NextPage();
                }

                continue;
            }

            if (y > contentTop)
                NextPage();

            var placed = Math.Min(h, contentBottom - y);
            list.Add(Section(item, pageNo, y, placed));
            y += placed;
        }

        return list
            .OrderBy(s => s.Page)
            .ThenBy(s => s.YMm)
            .ToList();
    }

    /// <summary>
    /// Dialysis column headers for the designer element: <c>columnHeaders</c> (HD list; the two HDF
    /// substitute headers are inserted after VP when the session is HDF), else the variant's
    /// <c>sections</c> node, else the engine default (dual HDF header).
    /// </summary>
    public static IReadOnlyList<string>? DialysisHeaders(
        HprpDesignerElement element,
        HprpPackage package,
        HemosheetReportViewModel vm)
    {
        var showHdf = HemosheetDialysisColumns.ShowHdf(vm);
        var expected = HemosheetDialysisColumns.HeaderColumnCount(showHdf);
        var custom = element.ColumnHeaders;
        if (custom is { Count: > 0 })
        {
            if (custom.Count == expected)
                return custom;
            var hdCount = HemosheetDialysisColumns.HeaderColumnCount(false);
            if (showHdf && custom.Count == hdCount)
            {
                var list = custom.ToList();
                list.InsertRange(HemosheetDialysisColumns.SubstituteInsertAfterIndex + 1, ["Substitute total", "Substitute rate"]);
                return list;
            }
        }

        return HprpHemosheetPlanInterpreter.TryDialysisHeaders(package, vm);
    }

    private static void ComposeItem(
        HemosheetDesignerFormSpec spec,
        IContainer c,
        DesignerItem item,
        HemosheetReportViewModel vm,
        HprpPackage package,
        int dialysisRows,
        Lazy<DesignerCanvasViewModel> designerVm,
        PdfReportContext context)
    {
        var w = item.Widget;
        if (Is(w, spec.DialysisWidget))
        {
            var headers = DialysisHeaders(item.Element, package, vm);
            var fill = HprpChrome.FileHeaderFillOrNull(item.Element.Chrome)
                ?? HprpChrome.FileHeaderFillOrNull(HprpHemosheetPlanInterpreter.TryDialysisChrome(package));
            if (fill is null)
            {
                spec.ComposeDialysis(c, vm, dialysisRows, headers);
            }
            else
            {
                using (ReportSectionHeaderChrome.Begin(fill))
                    spec.ComposeDialysis(c, vm, dialysisRows, headers);
            }
        }
        else if (w is not null && spec.Owns(w))
        {
            spec.ComposeSection(c, w, vm);
        }
        else
        {
            // Any other designer element: fixed box height, full content width unless resized.
            var e = item.Element;
            IContainer box = c.Height(Math.Max(1f, e.Box.HMm), Unit.Millimetre);
            if (e.ManualWidth && e.Box.WMm > 0)
                box = box.AlignLeft().Width(e.Box.WMm, Unit.Millimetre);
            box.Element(x => DesignerPageComposer.ComposeFlowElement(x, e, designerVm.Value, context));
        }
    }

    internal static bool Is(string? widget, string id) =>
        string.Equals(widget, id, StringComparison.OrdinalIgnoreCase);

    private static HemosheetDesignerSection Section(DesignerItem item, int pageNo, float y, float h) =>
        new(
            item.Element.Id ?? "",
            item.Widget,
            string.IsNullOrWhiteSpace(item.Element.Band) ? "content" : item.Element.Band!.Trim().ToLowerInvariant(),
            pageNo,
            MathF.Round(y, 2),
            MathF.Round(h, 2));
}

/// <summary>One designer section box on the printed page (mm from the page top-left).</summary>
public sealed record HemosheetDesignerSection(string Id, string? Widget, string Band, int Page, float YMm, float HMm);

/// <summary>Public entry for Studio / API: section boxes of a clinical-03 designer variant.</summary>
public static class HemosheetDesignerMeasure
{
    /// <summary>Null when the package is not a designer hemosheet the engine knows.</summary>
    public static IReadOnlyList<HemosheetDesignerSection>? Measure(
        HprpPackage package,
        HemosheetReportViewModel vm,
        JsonElement? data)
    {
        var spec = SpecFor(package);
        return spec is null ? null : HemosheetDesignerEngine.Measure(spec, package, vm, data);
    }

    internal static HemosheetDesignerFormSpec? SpecFor(HprpPackage package)
    {
        if (!HprpLayoutModes.IsDesigner(package.Manifest))
            return null;
        var kind = package.Manifest.LayoutKind?.Trim();
        if (string.Equals(kind, "ThaiUrForm", StringComparison.OrdinalIgnoreCase))
            return ThaiUr.ThaiUrHemosheetForm.DesignerSpec;
        if (string.Equals(kind, "DefaultForm", StringComparison.OrdinalIgnoreCase))
            return Default.DefaultHemosheetForm.DesignerSpec;
        return null;
    }
}
