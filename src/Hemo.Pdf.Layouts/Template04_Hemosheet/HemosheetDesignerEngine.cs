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
using Hemo.Pdf.Sections.ThaiUr;
using QuestPDF.Elements;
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

    /// <summary>qe11: height reserved by the page-number footer when no footer band is set (mm).</summary>
    public virtual float PageNumberFooterMm => 7f;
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

    /// <summary>qe11: content-band height (mm) of one page, for element fill / bottom snap.</summary>
    public float ContentHeightMm { get; set; }

    /// <summary>qe11: beside gaps of the page, for element rows.</summary>
    public HprpDesignerGaps Gaps { get; set; } = new();

    /// <summary>qe11: content width (mm).</summary>
    public float ContentWidthMm { get; set; } = 206f;
}

/// <summary>qe11: one stacked unit — a single item, or a row of element items placed beside each other.</summary>
internal sealed record DesignerUnit(IReadOnlyList<DesignerItem> Items, float HeightMm, bool Row);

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
        var plan = Plan(spec, package, vm, context.Data is JsonElement je ? je : null, page);
        var lazyVm = new Lazy<DesignerCanvasViewModel>(designerVm);

        void Stack(IContainer c, IReadOnlyList<DesignerItem> items, bool contentBand) =>
            c.DefaultTextStyle(spec.BaseText).Column(col =>
            {
                var units = Units(spec, items);
                var used = units.Sum(u => u.HeightMm);
                var snapped = false;
                // qe11 Phase 2: with an element dialysis (fill) table the C# form does not push the footer to
                // the page bottom — leftover space stays under the footer (HDF sample). Same rule as Measure.
                var hasFill = units.Any(u => u.Items.Any(i => Is(i.Widget, spec.DialysisWidget) || IsFillTable(spec, i)));
                // Bottom pin: a layout whose dialysis fill table has chrome.grow (default-designer) keeps its
                // bottom block flush with the bottom of the content band (see BottomPinComponent).
                var pinFill = contentBand && items.Any(i => IsFillTable(spec, i) && i.Element.Chrome?.Grow == true);
                var pinFrom = pinFill ? BottomBlockStart(units) : -1;
                var unitIndex = -1;
                foreach (var unit in units)
                {
                    unitIndex++;
                    if (unitIndex == pinFrom)
                    {
                        var tail = units.Skip(pinFrom).ToList();
                        var head = tail.Take(tail.Count - 1).ToList();
                        var last = tail[^1];
                        col.Item().Dynamic(new BottomPinComponent(
                            x =>
                            {
                                foreach (var t in head)
                                {
                                    if (t.Row)
                                        x.Item().ShowEntire().Element(y => ComposeRow(spec, y, t, vm, package, plan, lazyVm, context));
                                    else
                                        x.Item().ShowEntire().Element(y => ComposeItem(spec, y, t.Items[0], vm, package, plan.DialysisRows, lazyVm, context));
                                }
                            },
                            (c, extraMm) =>
                            {
                                if (last.Row)
                                    ComposeRow(spec, c, last, vm, package, plan, lazyVm, context);
                                else
                                    ComposeItem(spec, c, last.Items[0], vm, package, plan.DialysisRows, lazyVm, context, extraMm);
                            },
                            tail.Sum(t => t.HeightMm),
                            plan.ContentHeightMm));
                        continue;
                    }

                    if (pinFrom >= 0 && unitIndex > pinFrom)
                        continue;

                    // qe11 / qe18: chrome.vAlign=bottom pins this block (and any trailing units) to the
                    // bottom of its page's content band, working on both single-page and multi-page flows.
                    if (contentBand && !pinFill && !snapped && IsSnapBottomUnit(spec, unit))
                    {
                        var tail = units.Skip(unitIndex).ToList();
                        col.Item().ExtendVertical().AlignBottom().Element(c =>
                            c.ShowEntire().Column(tailCol =>
                            {
                                if (plan.Gaps.BelowMm > 0.01f)
                                    tailCol.Spacing(plan.Gaps.BelowMm, Unit.Millimetre);
                                foreach (var t in tail)
                                {
                                    if (t.Row)
                                        tailCol.Item().Element(x => ComposeRow(spec, x, t, vm, package, plan, lazyVm, context));
                                    else
                                        tailCol.Item().Element(x => ComposeItem(spec, x, t.Items[0], vm, package, plan.DialysisRows, lazyVm, context));
                                }
                            }));
                        snapped = true;
                        break;
                    }

                    if (unit.Row)
                        col.Item().Element(x => ComposeRow(spec, x, unit, vm, package, plan, lazyVm, context));
                    else
                        col.Item().Element(x => ComposeItem(spec, x, unit.Items[0], vm, package, plan.DialysisRows, lazyVm, context));
                }
            });

        return HprpQuestPages.Create(
            page,
            header: plan.Header.Count > 0 ? c => Stack(c, plan.Header, false) : null,
            content: c => Stack(c, plan.Content, true),
            // qe11: page.pageNumber "none" — an empty footer replaces the renderer's default "n / m".
            footer: plan.Footer.Count > 0
                ? c => Stack(c, plan.Footer, false)
                : string.Equals(package.Layout.Page?.PageNumber?.Trim(), "none", StringComparison.OrdinalIgnoreCase)
                    ? _ => { }
                    : null);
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
        JsonElement? data,
        HprpResolvedPage? pageOrNull = null)
    {
        var page = pageOrNull ?? HprpPageLayout.FromPackage(package, HprpPageFallback.Uniform(spec.PageMarginMm));
        var plan = new DesignerPlan
        {
            ContentHeightMm = PageHeightMm - page.Top - page.Bottom,
            ContentWidthMm = Math.Max(10f, 210f - page.Left - page.Right),
            Gaps = HprpPageLayout.ResolveDesignerGaps(package.Layout.Page, page.Left, 2f),
        };
        // qe11 Phase 2: element layouts may gate sections on computed thaiur.* flags (omitWhenEmpty), so
        // evaluate omitWhenEmpty on the enriched data (no-op when the caller already added `thaiur`,
        // and for layouts without data-driven markers).
        var omitData = package.Layout.Elements.Any(e => HasDataDrivenMarker(e) || HasThaiUrOmit(e))
            ? EnrichedData(data, vm)
            : data;
        var elements = HprpDesignerOmit.FilterForFlow(package.Layout.Elements, omitData, vm);
        // qe11 Phase 2: data-driven sizes (chrome.rowsFromBind tables, ThaiUR note rows, footer spacers).
        elements = ApplyDataDrivenSizes(elements, data, vm);
        var pageNumberNone = string.Equals(package.Layout.Page?.PageNumber?.Trim(), "none", StringComparison.OrdinalIgnoreCase);
        if (!HasFooterBand(elements) && !pageNumberNone)
            plan.ContentHeightMm -= spec.PageNumberFooterMm;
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
            var above = plan.Header.Sum(i => i.EstimateMm) + AboveMm(spec, plan.Content, dialysisAt);
            var below = plan.Footer.Sum(i => i.EstimateMm) + BelowMm(spec, plan.Content, dialysisAt);
            plan.DialysisRows = spec.PaintedRows(vm, spec.BudgetDialysisRows(vm, above, below));
            var d = plan.Content[dialysisAt];
            var headerMm = HemosheetDialysisColumns.HeaderHeightMm(HemosheetDialysisColumns.ShowHdf(vm), spec.RowHeightMm);
            plan.Content[dialysisAt] = d with { EstimateMm = headerMm + plan.DialysisRows * spec.RowHeightMm };
        }
        else
        {
            // qe11: an element-based dialysis table (config-table bound to dialysisRecords) absorbs the
            // leftover page height the same way, so the footer block stays at the bottom of the page.
            var fillAt = plan.Content.FindIndex(i => IsFillTable(spec, i));
            if (fillAt >= 0)
            {
                var above = plan.Header.Sum(i => i.EstimateMm) + AboveMm(spec, plan.Content, fillAt);
                // qe11: the C# budget reserves TopBandContentSlackMm (12 mm) above the dialysis table
                // (dense top band adds it via BudgetSlackMm). An element top band has no such slack, so
                // add the owned top-band slack here to keep the same row count as the C# form.
                // Element layouts declare it with chrome.budgetSlackMm on the element(s) above the table.
                above += plan.Content.Take(fillAt).Sum(i => Math.Max(0f, i.Element.Chrome?.BudgetSlackMm ?? 0f));
                var below = plan.Footer.Sum(i => i.EstimateMm) + BelowMm(spec, plan.Content, fillAt);
                var fillEl = plan.Content[fillAt].Element;
                var headerMm = Math.Max(0f, fillEl.Chrome?.HeaderHeightMm ?? spec.RowHeightMm * 2f);
                var rowMm = fillEl.Chrome?.RowHeightMm ?? spec.RowHeightMm;
                var rows = fillEl.Chrome?.Grow == true
                    ? BudgetFillRowsForPage(vm, plan.ContentHeightMm, above, below, headerMm, rowMm)
                    : spec.PaintedRows(vm, spec.BudgetDialysisRows(vm, above, below));
                plan.DialysisRows = rows;
                plan.Content[fillAt] = plan.Content[fillAt] with { EstimateMm = headerMm + rows * rowMm };
            }
        }

        return plan;
    }

    // ───────────── qe11 Phase 2: data-driven sizes ─────────────

    private static JsonElement? EnrichedData(JsonElement? data, HemosheetReportViewModel vm)
    {
        if (data is not { ValueKind: JsonValueKind.Object } d)
            return data;
        if (d.TryGetProperty("thaiur", out _))
            return d;
        return ThaiUrDesignerFields.Enrich(d, vm);
    }

    private static int? ArrayLength(JsonElement? data, string? path)
    {
        if (data is null || string.IsNullOrWhiteSpace(path))
            return null;
        var arr = Hemo.Pdf.Core.Hprp.HprpJsonPath.Select(data, path);
        return arr is { ValueKind: JsonValueKind.Array } a ? Math.Max(1, a.GetArrayLength()) : null;
    }

    private static HprpDesignerElement WithHeightMm(HprpDesignerElement e, float h) =>
        e.WithBox(new HprpDesignerBox { XMm = e.Box.XMm, YMm = e.Box.YMm, WMm = e.Box.WMm, HMm = h });

    /// <summary>
    /// Adjusts element boxes to the data before planning: config-tables with <c>chrome.rowsFromBind</c>
    /// grow to header + rows × row height; rows with <c>chrome.wrapReserveBind</c> reserve the C# wrap
    /// estimate in the spacers; columns with <c>chrome.balance = "column"</c> grow their
    /// <c>chrome.spacer</c> child so they share one bottom edge (ThaiUR ComposeBand).
    /// Layouts without these markers are returned unchanged.
    /// </summary>
    private static IReadOnlyList<HprpDesignerElement> ApplyDataDrivenSizes(
        IReadOnlyList<HprpDesignerElement> elements,
        JsonElement? data,
        HemosheetReportViewModel vm)
    {
        if (!elements.Any(HasDataDrivenMarker))
            return elements;
        var enriched = EnrichedData(data, vm);
        var sized = elements.Select(e => SizeElement(e, enriched)).ToList();
        // Grow wrapped note rows first so BalanceColumns aligns column bottoms to actual rendered height.
        sized = sized.Select(e => GrowWrapRows(e, enriched)).ToList();
        sized = BalanceColumns(sized, enriched);
        return sized;
    }

    /// <summary>
    /// qe11: a row with <c>chrome.wrapReserveBind</c> is a C# <c>MinHeight</c> row (ThaiUR nurse notes):
    /// wrapped text makes it lines × font size (line height 1) + 0.8 pt padding when that is taller than
    /// the box. The ComposeBand spacers keep using the 3.4 mm/line estimate (see <see cref="BalanceColumns"/>),
    /// exactly like the C# form, so only the rows and what follows them move.
    /// </summary>
    private static HprpDesignerElement GrowWrapRows(HprpDesignerElement e, JsonElement? data)
    {
        if (e.Children is not { Count: > 0 } kids)
            return e;

        if (!string.IsNullOrWhiteSpace(e.Chrome?.WrapReserveBind) && IsRowGroup(e))
        {
            var bind = e.Chrome!.WrapReserveBind!;
            var text = Hemo.Pdf.Core.Hprp.HprpJsonPath.AsString(Hemo.Pdf.Core.Hprp.HprpJsonPath.Select(data, bind)) ?? "";
            var textKid = kids.FirstOrDefault(k => k.Segments?.Any(s => string.Equals(s.Bind?.Trim(), bind.Trim(), StringComparison.Ordinal)) == true);
            if (textKid is null || string.IsNullOrWhiteSpace(text))
                return e;
            const float ptPerMm = 72f / 25.4f;
            var fontSize = textKid.Chrome?.FontSize is > 0 and < 48 ? textKid.Chrome.FontSize.Value : HemosheetThaiUrStyle.BaseFontSize;
            var widthPt = textKid.Box.WMm * ptPerMm - 2f;
            var lines = Math.Clamp(Hemo.Pdf.Rendering.TextWidthEstimator.EstimateLines(text.Trim(), widthPt, fontSize), 1, NoteMaxLines(e));
            var needMm = (lines * fontSize + 0.8f) / ptPerMm;
            var h = ElementHeight(e);
            if (needMm <= h + 0.01f)
                return e;
            var grown = kids.Select(k => WithHeightMm(k, needMm)).ToList();
            return WithHeightMm(e.WithBoxAndChildren(e.Box, grown), needMm);
        }

        var sizedKids = kids.Select(k => GrowWrapRows(k, data)).ToList();
        var result = e.WithBoxAndChildren(e.Box, sizedKids);
        if (IsGroupElement(result))
        {
            var gh = ElementHeight(result);
            if (Math.Abs(gh - result.Box.HMm) > 0.01f)
                result = WithHeightMm(result, gh);
        }
        return result;
    }

    private static bool HasDataDrivenMarker(HprpDesignerElement e) =>
        !string.IsNullOrWhiteSpace(e.Chrome?.RowsFromBind)
        || !string.IsNullOrWhiteSpace(e.Chrome?.WrapReserveBind)
        || IsBalanceColumn(e)
        || e.Chrome?.Spacer == true
        || (e.Children is { Count: > 0 } kids && kids.Any(HasDataDrivenMarker));

    private static bool IsBalanceColumn(HprpDesignerElement e) =>
        string.Equals(e.Chrome?.Balance?.Trim(), "column", StringComparison.OrdinalIgnoreCase);

    /// <summary>omitWhenEmpty on a computed thaiur.* path needs the enriched data to evaluate.</summary>
    private static bool HasThaiUrOmit(HprpDesignerElement e) =>
        (e.OmitWhenEmpty?.Trim().TrimStart('$').TrimStart('.') ?? "") is var omit
            && (omit.StartsWith("thaiur.", StringComparison.OrdinalIgnoreCase)
                // HEM-1074 (G): the Default form's computed binds (DefaultDesignerFields) need the same enrichment.
                || omit.StartsWith("defaultForm.", StringComparison.OrdinalIgnoreCase)
                || omit.StartsWith("rama.", StringComparison.OrdinalIgnoreCase))
        || (e.Children is { Count: > 0 } kids && kids.Any(HasThaiUrOmit));

    private static HprpDesignerElement SizeElement(HprpDesignerElement e, JsonElement? data)
    {
        var result = e;
        if (e.Children is { Count: > 0 } kids)
        {
            var sizedKids = kids.Select(k => SizeElement(k, data)).ToList();
            result = e.WithBoxAndChildren(e.Box, sizedKids);
        }

        if (!string.IsNullOrWhiteSpace(result.Chrome?.RowsFromBind)
            && string.Equals(result.Type, HprpDesignerElementTypes.ConfigTable, StringComparison.OrdinalIgnoreCase)
            && ArrayLength(data, result.Chrome!.RowsFromBind) is { } rows)
        {
            var headerMm = Math.Max(0f, result.Chrome.HeaderHeightMm ?? 0f);
            var rowMm = result.Chrome.RowHeightMm ?? 4.6f;
            var need = headerMm + rows * rowMm;
            if (need > result.Box.HMm + 0.01f)
                result = WithHeightMm(result, need);
        }

        // Group heights follow children (column: sum, row: max).
        if (IsGroupElement(result) && result.Children is { Count: > 0 })
        {
            var h = ElementHeight(result);
            if (Math.Abs(h - result.Box.HMm) > 0.01f)
                result = WithHeightMm(result, h);
        }

        return result;
    }

    private static int EstimateNoteLines(string display, int maxLines)
    {
        if (string.IsNullOrWhiteSpace(display) || display == "-")
            return 1;
        var lines = (int)Math.Ceiling(display.Trim().Length / 56.0);
        return Math.Clamp(lines, 1, maxLines);
    }

    /// <summary>
    /// HEM-1074 (G): max wrapped lines of a chrome.wrapReserveBind note row — chrome.cellMaxLines
    /// (Default form: 2), else the ThaiUR nurse-note limit (4).
    /// </summary>
    private static int NoteMaxLines(HprpDesignerElement e) =>
        e.Chrome?.CellMaxLines is >= 1 and <= 20 ? e.Chrome.CellMaxLines.Value : HemosheetThaiUrStyle.NurseNoteMaxLines;

    /// <summary>Sum of (lines - 1) × 3.4 mm over descendants with chrome.wrapReserveBind (C# note floor estimate).</summary>
    private static float WrapReserveMm(HprpDesignerElement e, JsonElement? data)
    {
        var total = 0f;
        if (!string.IsNullOrWhiteSpace(e.Chrome?.WrapReserveBind))
        {
            var text = Hemo.Pdf.Core.Hprp.HprpJsonPath.AsString(
                Hemo.Pdf.Core.Hprp.HprpJsonPath.Select(data, e.Chrome!.WrapReserveBind)) ?? "";
            total += (EstimateNoteLines(text, NoteMaxLines(e)) - 1) * 3.4f;
        }

        foreach (var k in e.Children ?? [])
            total += WrapReserveMm(k, data);
        return total;
    }

    /// <summary>
    /// qe11: top-level groups with chrome.balance = "column" (beside each other) share one bottom edge:
    /// each column's chrome.spacer child grows to fill the gap to the tallest column, counting the
    /// wrap reserve of chrome.wrapReserveBind rows (ThaiUR ComposeBand spacers). A missing spacer is
    /// inserted before the column's last child. Columns without the marker are untouched.
    /// </summary>
    private static List<HprpDesignerElement> BalanceColumns(List<HprpDesignerElement> elements, JsonElement? data)
    {
        var cols = elements.Select((e, i) => (e, i)).Where(x => IsBalanceColumn(x.e)).ToList();
        if (cols.Count < 2)
            return elements;

        static bool IsSpacer(HprpDesignerElement k) => k.Chrome?.Spacer == true;
        float Natural(HprpDesignerElement col) =>
            (col.Children ?? []).Where(k => !IsSpacer(k)).Sum(ElementHeight);

        var target = cols.Max(x => Natural(x.e));
        foreach (var (col, index) in cols)
        {
            var gap = target - Natural(col);
            var kids = (col.Children ?? []).ToList();
            var spacerAt = kids.FindIndex(IsSpacer);
            if (gap > 0.05f)
            {
                if (spacerAt >= 0)
                {
                    kids[spacerAt] = WithHeightMm(kids[spacerAt], gap);
                }
                else
                {
                    kids.Insert(Math.Max(0, kids.Count - 1), new HprpDesignerElement
                    {
                        Id = (col.Id ?? "balance") + "-spacer",
                        Type = HprpDesignerElementTypes.BoxText,
                        Band = HprpDesignerBands.Content,
                        Place = "below",
                        Box = new HprpDesignerBox { WMm = col.Box.WMm, HMm = gap },
                        Bind = "thaiur.__blank",
                        Chrome = new HprpChrome { Border = "none", HeaderFill = "#FFFFFF", Spacer = true },
                    });
                }
            }
            else if (spacerAt >= 0)
            {
                kids.RemoveAt(spacerAt);
            }

            var rebuilt = col.WithBoxAndChildren(col.Box, kids);
            elements[index] = WithHeightMm(rebuilt, ElementHeight(rebuilt));
        }

        return elements;
    }

    private static bool HasFooterBand(IReadOnlyList<HprpDesignerElement> elements) =>
        elements.Any(e => e.Band?.Trim().ToLowerInvariant() is HprpDesignerBands.Footer or HprpDesignerBands.SuperFooter);

    // ───────────── qe11: element-based layouts (beside rows, groups, fill, bottom snap) ─────────────

    private static bool IsOwned(HemosheetDesignerFormSpec spec, DesignerItem item) =>
        item.Widget is not null && (spec.Owns(item.Widget) || Is(item.Widget, spec.DialysisWidget));

    private static bool IsBeside(DesignerItem item) =>
        string.Equals(item.Element.Place?.Trim(), "beside", StringComparison.OrdinalIgnoreCase);

    private static bool IsGroupElement(HprpDesignerElement e) =>
        string.Equals(e.Type, HprpDesignerElementTypes.Group, StringComparison.OrdinalIgnoreCase);

    /// <summary>Element-based dialysis table: a non-dense config-table bound to <c>dialysisRecords</c>.</summary>
    /// <summary>
    /// Fills leftover page-1 height with blank dialysis rows when the layout's fill table has
    /// <c>chrome.grow: true</c>, pinning the bottom section flush to the page bottom. When real
    /// records exceed page 1, returns all real records so later pages paginate cleanly without overlap.
    /// </summary>
    private static int BudgetFillRowsForPage(
        HemosheetReportViewModel vm,
        float contentHeightMm,
        float aboveMm,
        float belowMm,
        float headerMm,
        float rowMm)
    {
        const float pageFillSafetyMm = 0.6f;
        var available = contentHeightMm - pageFillSafetyMm - aboveMm - belowMm - headerMm;
        var maxRows = rowMm > 0.1f ? (int)Math.Floor(available / rowMm) : 1;
        if (maxRows < 1)
            maxRows = 1;
        var dataRows = vm.DialysisRecords.Count;
        return dataRows > maxRows ? dataRows : maxRows;
    }

    /// <summary>Index of the bottom block: the last unit, plus the beside row right above it.</summary>
    private static int BottomBlockStart(IReadOnlyList<DesignerUnit> units)
    {
        if (units.Count == 0)
            return -1;
        var start = units.Count - 1;
        if (start > 0 && units[start - 1].Row)
            start--;
        return start;
    }

    /// <summary>
    /// Bottom pin for grow-fill layouts. Page-aware: reads the space left on the page under the
    /// preceding content. A block that starts at the top of a continuation page is pushed down so its
    /// bottom edge lands on the bottom of the content band; a block that follows content on the same
    /// page is stretched: the closing section (chrome.grow column) gets the leftover fraction as extra
    /// height, so its frame reaches the bottom of the content band. When the block does not fit in the
    /// space left, nothing is drawn and the block moves to the next page.
    /// The natural height comes from the plan estimates (QuestPDF cannot measure Layers content on an
    /// infinite canvas), corrected by <see cref="EstimateAdjustMm"/> measured from renders.
    /// </summary>
    private sealed class BottomPinComponent : IDynamicComponent
    {
        private const float PtToMm = 25.4f / 72f;
        private const float ContinuationGapMm = 40f;
        private const float EpsilonMm = 0.0f;

        private readonly Action<ColumnDescriptor> _composeHead;
        private readonly Action<IContainer, float> _composeLast;
        private readonly float _estimateMm;
        private readonly float _contentHeightMm;
        public BottomPinComponent(
            Action<ColumnDescriptor> composeHead,
            Action<IContainer, float> composeLast,
            float estimateMm,
            float contentHeightMm)
        {
            _composeHead = composeHead;
            _composeLast = composeLast;
            _estimateMm = estimateMm;
            _contentHeightMm = contentHeightMm;
        }

        private void Natural(ColumnDescriptor col, float extraLastMm)
        {
            _composeHead(col);
            col.Item().Element(c => _composeLast(c, extraLastMm));
        }

        public DynamicComponentComposeResult Compose(DynamicContext context)
        {
            var natural = _estimateMm;
            var avail = context.AvailableSize.Height * PtToMm;
            var free = avail - natural;
            var atPageTop = avail >= _contentHeightMm - 1f;

            if (free < -0.05f && !atPageTop)
            {
                return new DynamicComponentComposeResult
                {
                    Content = context.CreateElement(_ => { }),
                    HasMoreContent = true,
                };
            }

            var content = context.CreateElement(c =>
            {
                if (free <= 0.2f)
                    c.Column(col => Natural(col, 0f));
                else if (atPageTop && free > ContinuationGapMm)
                    c.PaddingTop(free - EpsilonMm, Unit.Millimetre).Column(col => Natural(col, 0f));
                else
                    c.Column(col => Natural(col, free - EpsilonMm));
            });

            return new DynamicComponentComposeResult { Content = content, HasMoreContent = false };
        }
    }

    internal static bool IsFillTable(HemosheetDesignerFormSpec spec, DesignerItem item) =>
        !IsOwned(spec, item)
        && string.Equals(item.Element.Type, HprpDesignerElementTypes.ConfigTable, StringComparison.OrdinalIgnoreCase)
        && IsDialysisRowsPath(item.Element.BindRows);

    /// <summary>Rows paths of an element dialysis table: <c>dialysisRecords</c> or the computed <c>thaiur.dialysis.*Rows</c> / <c>defaultForm.dialysis.*Rows</c>.</summary>
    private static bool IsDialysisRowsPath(string? bindRows)
    {
        var p = (bindRows ?? "").Trim().TrimStart('$').TrimStart('.');
        return p.Equals("dialysisRecords", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("thaiur.dialysis.", StringComparison.OrdinalIgnoreCase)
            // HEM-1074 (G): Default form computed rows (DefaultDesignerFields).
            || p.StartsWith("defaultForm.dialysis.", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("rama.dialysis.", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>qe11 Phase 2: <c>direction: "row"</c> group — children side by side (ThaiUR inner columns).</summary>
    private static bool IsRowGroup(HprpDesignerElement e) =>
        IsGroupElement(e) && string.Equals(e.Direction?.Trim(), "row", StringComparison.OrdinalIgnoreCase);

    private static float ElementHeight(HprpDesignerElement e)
    {
        if (IsRowGroup(e) && e.Children is { Count: > 0 } rowKids)
            return Math.Max(1f, rowKids.Max(ElementHeight));
        if (IsGroupElement(e) && e.Children is { Count: > 0 } kids)
            return Math.Max(1f, PadTopMm(e) + kids.Sum(ElementHeight));
        return Math.Max(1f, e.Box.HMm);
    }

    /// <summary>HEM-1074 (G): chrome.padTopPt of a column group, in mm (0 when unset / out of range).</summary>
    private static float PadTopMm(HprpDesignerElement e) =>
        e.Chrome?.PadTopPt is > 0 and <= 72 ? e.Chrome.PadTopPt.Value * 25.4f / 72f : 0f;

    /// <summary>Height of a content range as stacked units (beside rows take the tallest item).</summary>
    private static float UnitsHeight(HemosheetDesignerFormSpec spec, IEnumerable<DesignerItem> items) =>
        Units(spec, items.ToList()).Sum(u => u.HeightMm);

    private static float AboveMm(HemosheetDesignerFormSpec spec, List<DesignerItem> content, int at)
    {
        var before = content.Take(at).ToList();
        // Layouts without beside rows keep the original per-item sum (baseline identical).
        return before.Any(IsBeside) && before.All(i => !IsOwned(spec, i))
            ? UnitsHeight(spec, before)
            : before.Sum(i => i.EstimateMm);
    }

    private static float BelowMm(HemosheetDesignerFormSpec spec, List<DesignerItem> content, int at)
    {
        var after = content.Skip(at + 1).ToList();
        return after.Any(IsBeside) && after.All(i => !IsOwned(spec, i))
            ? UnitsHeight(spec, after)
            : after.Sum(i => i.EstimateMm);
    }

    private static List<DesignerUnit> Units(HemosheetDesignerFormSpec spec, IReadOnlyList<DesignerItem> items)
    {
        var units = new List<DesignerUnit>();
        var i = 0;
        while (i < items.Count)
        {
            var row = new List<DesignerItem> { items[i] };
            var j = i + 1;
            while (j < items.Count && IsBeside(items[j]))
            {
                row.Add(items[j]);
                j++;
            }

            // Rows that touch a dense C# section keep the old stacked behaviour.
            if (row.Count > 1 && row.All(r => !IsOwned(spec, r)))
                units.Add(new DesignerUnit(row, row.Max(HeightOf), true));
            else
                foreach (var r in row)
                    units.Add(new DesignerUnit([r], HeightOf(r), false));
            i = j;
        }

        return units;
    }

    private static float HeightOf(DesignerItem item) =>
        IsGroupElement(item.Element) ? ElementHeight(item.Element) : item.EstimateMm;

    private static bool IsSnapBottomUnit(HemosheetDesignerFormSpec spec, DesignerUnit unit) =>
        unit.Items.Any(i => !IsOwned(spec, i) && HprpChrome.IsSnapBottom(i.Element.Chrome));

    private static void ComposeRow(
        HemosheetDesignerFormSpec spec,
        IContainer c,
        DesignerUnit unit,
        HemosheetReportViewModel vm,
        HprpPackage package,
        DesignerPlan plan,
        Lazy<DesignerCanvasViewModel> designerVm,
        PdfReportContext context)
    {
        var gaps = plan.Gaps;
        var contentW = plan.ContentWidthMm;
        var row = unit.Items;
        // Collapsed borders (negative step) cannot overlap inside a QuestPDF row: use no gap there.
        var gapMm = Math.Max(0f, gaps.BesideMm);
        var gapTotal = gapMm * Math.Max(0, row.Count - 1);

        const float minW = 5f;
        var autoCount = row.Count(e => !e.Element.ManualWidth);
        var fixedW = row.Where(e => e.Element.ManualWidth)
            .Sum(e => Math.Clamp(e.Element.Box.WMm > 0 ? e.Element.Box.WMm : minW, minW, contentW));
        var remain = Math.Max(minW * autoCount, contentW - fixedW - gapTotal);
        var autoW = autoCount > 0 ? remain / autoCount : 0f;

        var usedW = fixedW + (autoCount > 0 ? remain : 0f) + gapTotal;
        var trailingW = autoCount == 0 ? Math.Max(0f, contentW - usedW) : 0f;

        c.Row(r =>
        {
            for (var k = 0; k < row.Count; k++)
            {
                var item = row[k];
                var w = item.Element.ManualWidth
                    ? Math.Clamp(item.Element.Box.WMm > 0 ? item.Element.Box.WMm : minW, minW, contentW)
                    : Math.Max(minW, autoW);
                var stretch = IsGroupElement(item.Element) ? unit.HeightMm : 0f;
                if (k > 0 && gapMm > 0)
                    r.ConstantItem(gapMm, Unit.Millimetre);

                // Relative weights (not constant mm): constant widths that add up to the full content
                // width overflow by rounding and QuestPDF wraps the row.
                r.RelativeItem(Math.Max(0.1f, w))
                    .Height(unit.HeightMm, Unit.Millimetre)
                    .Element(x => ComposeElement(spec, x, item, vm, package, plan.DialysisRows, designerVm, context, unit.HeightMm, stretch));
            }

            if (trailingW > 0.5f)
                r.RelativeItem(trailingW);
        });
    }

    /// <summary>Draws a non-dense designer element (or a group of them) at <paramref name="heightMm"/>.</summary>
    private static void ComposeElement(
        HemosheetDesignerFormSpec spec,
        IContainer c,
        DesignerItem item,
        HemosheetReportViewModel vm,
        HprpPackage package,
        int dialysisRows,
        Lazy<DesignerCanvasViewModel> designerVm,
        PdfReportContext context,
        float heightMm,
        float stretchToMm = 0f)
    {
        var e = item.Element;
        if (IsGroupElement(e))
        {
            var kids = e.Children ?? [];
            if (IsRowGroup(e))
            {
                ComposeRowGroup(spec, c, e, kids, vm, package, dialysisRows, designerVm, context, heightMm, stretchToMm);
                return;
            }

            // HEM-1074 (G): chrome.grow column group — children flow in a QuestPDF column (MinHeight items) inside
            // the chrome paddings, like the C# Default header patient card.
            if (e.Chrome?.Grow == true)
            {
                ComposeGrowColumn(spec, c, e, kids, vm, package, dialysisRows, designerVm, context);
                return;
            }

            // qe11 Phase 2: column group stretched by a beside row / row group — the frame spans the
            // stretched height and a trailing row group absorbs the extra height (ThaiUR right column).
            var extra = stretchToMm > ElementHeight(e) + 0.01f ? stretchToMm - ElementHeight(e) : 0f;
            var lastKid = kids.Count > 0 ? kids[^1] : null;
            c.Layers(layers =>
            {
                layers.PrimaryLayer().Element(frame => DesignerPageComposer.ComposeFlowElement(frame, e, designerVm.Value, context));
                // qe11 Phase 2: children are placed by absolute offset, not a QuestPDF column. A column
                // hands each item only the space left below the previous ones and stops at the first item
                // that does not fit, and a Layers container never continues on the next page — so the last
                // rows of a tight 4.6 mm stack silently vanished. Each child gets its own layer.
                // qe11 Phase 2: chrome.vAlign=bottom on a column group stretched by a beside row pushes its
                // children to the bottom of the stretched frame (ThaiUR footer left column).
                var natural = kids.Sum(ElementHeight) + (extra > 0 && lastKid is not null && IsRowGroup(lastKid) ? extra : 0f);
                var frameAvail = Math.Max(ElementHeight(e), Math.Max(stretchToMm, heightMm));
                var offset = HprpChrome.IsSnapBottom(e.Chrome) && frameAvail > natural + PadTopMm(e) + 0.01f ? frameAvail - natural : PadTopMm(e);
                foreach (var kid in kids)
                {
                    var h = ElementHeight(kid);
                    if (extra > 0 && ReferenceEquals(kid, lastKid) && IsRowGroup(kid))
                        h += extra;
                    var kidItem = new DesignerItem(kid, null, h);
                    var top = offset;
                    layers.Layer().TranslateY(top, Unit.Millimetre).Height(h, Unit.Millimetre)
                        .Element(x => ComposeElement(spec, x, kidItem, vm, package, dialysisRows, designerVm, context, h));
                    offset += h;
                }

                // Column group frame painted again after its children: children (field-rows / box-text) paint a
                // white background over the frame, which erased the left/right borders of bordered column
                // groups (ThaiUR footer: divider between Nursing management and Health education).
                layers.Layer().Element(frame => DesignerPageComposer.ComposeFlowElement(frame, e, designerVm.Value, context));
            });
            return;
        }

        if (IsFillTable(spec, item))
        {
            // Box height = budgeted table height so the config-table rows share the leftover space.
            var filled = WithHeight(e, item.EstimateMm);
            c.Height(Math.Max(1f, item.EstimateMm), Unit.Millimetre)
                .Element(x => DesignerPageComposer.ComposeFlowElement(x, filled, designerVm.Value, context, dialysisRows > 0 ? dialysisRows : null));
            return;
        }

        var frameH = Math.Max(1f, heightMm > 0 ? heightMm : e.Box.HMm);
        if (stretchToMm > frameH && IsGroupElement(e) && !IsRowGroup(e))
            frameH = stretchToMm; // qe11 Phase 2: stretched column frame (inner column borders reach the bottom)
        IContainer box = c.Height(frameH, Unit.Millimetre);
        box.Element(x => DesignerPageComposer.ComposeFlowElement(x, e, designerVm.Value, context));
    }

    private static void ComposeGrowColumn(
        HemosheetDesignerFormSpec spec,
        IContainer c,
        HprpDesignerElement group,
        IReadOnlyList<HprpDesignerElement> kids,
        HemosheetReportViewModel vm,
        HprpPackage package,
        int dialysisRows,
        Lazy<DesignerCanvasViewModel> designerVm,
        PdfReportContext context)
    {
        static float Pt(float? v) => v is > 0 and <= 72 ? v.Value : 0f;
        c.Layers(layers =>
        {
            layers.PrimaryLayer().Element(frame => DesignerPageComposer.ComposeFlowElement(frame, group, designerVm.Value, context));
            layers.Layer()
                .PaddingLeft(Pt(group.Chrome?.PadLeftPt))
                .PaddingRight(Pt(group.Chrome?.PadRightPt))
                .PaddingTop(Pt(group.Chrome?.PadTopPt))
                .AlignTop()
                .Column(col =>
                {
                    foreach (var kid in kids)
                    {
                        if (IsGroupElement(kid))
                        {
                            var h = ElementHeight(kid);
                            col.Item().Element(x => ComposeElement(spec, x, new DesignerItem(kid, null, h), vm, package, dialysisRows, designerVm, context, h));
                        }
                        else
                        {
                            // The child sizes itself (a chrome.grow field-row is a MinHeight row).
                            col.Item().Element(x => DesignerPageComposer.ComposeFlowElement(x, kid, designerVm.Value, context));
                        }
                    }
                });
        });
    }

    /// <summary>
    /// qe11 Phase 2: row group — children side by side, stretched to the group height so inner
    /// column borders (child chrome border "thin"/left) reach the bottom like the C# MinHeight cells.
    /// </summary>
    private static void ComposeRowGroup(
        HemosheetDesignerFormSpec spec,
        IContainer c,
        HprpDesignerElement group,
        IReadOnlyList<HprpDesignerElement> kids,
        HemosheetReportViewModel vm,
        HprpPackage package,
        int dialysisRows,
        Lazy<DesignerCanvasViewModel> designerVm,
        PdfReportContext context,
        float heightMm,
        float stretchToMm = 0f)
    {
        const float minW = 5f;
        var groupW = group.Box.WMm > 0 ? group.Box.WMm : 205.7f;
        var grows = group.Chrome?.Grow == true;
        var autoCount = kids.Count(k => !k.ManualWidth);
        var fixedW = kids.Where(k => k.ManualWidth).Sum(k => Math.Clamp(k.Box.WMm > 0 ? k.Box.WMm : minW, minW, groupW));
        var remain = Math.Max(minW * autoCount, groupW - fixedW);
        var autoW = autoCount > 0 ? remain / autoCount : 0f;
        var h = Math.Max(Math.Max(1f, heightMm), stretchToMm);

        if (grows)
        {
            // HEM-1074 (G): chrome.grow — a C# MinHeight table row: every cell takes the tallest cell's height
            // (QuestPDF row items share the row height); each child is a chrome.grow (MinHeight) box.
            c.Layers(layers =>
            {
                layers.PrimaryLayer().Row(row =>
                {
                    foreach (var kid in kids)
                    {
                        var w = kid.ManualWidth
                            ? Math.Clamp(kid.Box.WMm > 0 ? kid.Box.WMm : minW, minW, groupW)
                            : Math.Max(minW, autoW);
                        row.RelativeItem(Math.Max(0.1f, w))
                            .Element(x => DesignerPageComposer.ComposeFlowElement(x, kid, designerVm.Value, context));
                    }
                });
                layers.Layer().Element(frame => DesignerPageComposer.ComposeFlowElement(frame, group, designerVm.Value, context));
            });
            return;
        }

        c.Layers(layers =>
        {
            // qe11: the frame (border / splitAtMm divider) is painted after the children. Children paint a
            // white background, and a nested row group's white fill covered the parent divider
            // (ThaiUR prescription / anticoagulant columns).
            layers.PrimaryLayer().Row(row =>
            {
                foreach (var kid in kids)
                {
                    var w = kid.ManualWidth
                        ? Math.Clamp(kid.Box.WMm > 0 ? kid.Box.WMm : minW, minW, groupW)
                        : Math.Max(minW, autoW);
                    var kidH = ElementHeight(kid);
                    var kidItem = new DesignerItem(kid, null, kidH);
                    // Stretch the child's frame (border) to the row height; its content stays top-aligned.
                    row.RelativeItem(Math.Max(0.1f, w))
                        .Element(x => ComposeElement(spec, x, kidItem, vm, package, dialysisRows, designerVm, context, kidH, h));
                }
            });
            layers.Layer().Element(frame => DesignerPageComposer.ComposeFlowElement(frame, group, designerVm.Value, context));
        });
        _ = h;
    }

    private static HprpDesignerElement WithHeight(HprpDesignerElement e, float h) =>
        e.WithBox(new HprpDesignerBox { XMm = e.Box.XMm, YMm = e.Box.YMm, WMm = e.Box.WMm, HMm = h });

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
        var plan = Plan(spec, package, vm, data, page);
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
        var contentUnits = Units(spec, plan.Content);
        var snapDone = false;
        foreach (var unit in contentUnits)
        {
            // qe11: beside rows of element blocks share one y; report each item of the row.
            if (unit.Row)
            {
                var rowH = unit.HeightMm;
                if (y + rowH > contentBottom + 0.01f && y > contentTop)
                    NextPage();
                foreach (var member in unit.Items)
                    list.Add(Section(member, pageNo, y, Math.Min(rowH, contentBottom - y)));
                y += rowH;
                continue;
            }

            var hasFill = contentUnits.Any(u => u.Items.Any(i => Is(i.Widget, spec.DialysisWidget) || IsFillTable(spec, i)));
            if (!snapDone && !hasFill && IsSnapBottomUnit(spec, unit))
            {
                var idx = contentUnits.IndexOf(unit);
                var tail = contentUnits.Skip(idx).Sum(u => u.HeightMm);
                if (contentBottom - tail > y)
                    y = contentBottom - tail;
                snapDone = true;
            }

            var item = unit.Items[0];
            var h = IsGroupElement(item.Element) ? HeightOf(item) : item.EstimateMm;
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
        PdfReportContext context,
        float extraMm = 0f)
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
        else if (IsGroupElement(item.Element) || IsFillTable(spec, item))
        {
            // qe11: groups and element-based dialysis tables.
            var target = c;
            if (item.Element.ManualWidth && item.Element.Box.WMm > 0)
                target = target.AlignLeft().Width(item.Element.Box.WMm, Unit.Millimetre);
            var h = (IsFillTable(spec, item) ? item.EstimateMm : HeightOf(item)) + Math.Max(0f, extraMm);
            // HEM-1074 (G): a chrome.grow row group is a C# MinHeight table row (Default fluid summary).
            if (IsRowGroup(item.Element) && item.Element.Chrome?.Grow == true)
                target = target.MinHeight(Math.Max(1f, h), Unit.Millimetre);
            else
                target = target.Height(Math.Max(1f, h), Unit.Millimetre);
            target.Element(x => ComposeElement(spec, x, item, vm, package, dialysisRows, designerVm, context, h));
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
        if (string.Equals(kind, Rama.RamaHemosheetDesigner.LayoutKind, StringComparison.OrdinalIgnoreCase))
            return Rama.RamaHemosheetDesigner.DesignerSpec;
        return null;
    }
}
