using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Core.Models.Clinical;
using Hemo.Pdf.Core.Rendering;
using Hemo.Pdf.Layouts.Clinical.Clinical05_ProgressNote;
using Hemo.Pdf.Sections.Helpers;
using Hemo.Pdf.Sections.ThaiUr;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Layouts.Table;

/// <summary>
/// QuestPDF renderer for <see cref="HprpTableLayoutModel"/>.
/// All cells sit in fixed-height slots; text goes through <see cref="PdfFitText"/> so an
/// overflowing cell is clamped with "…" and reported instead of dropping later rows.
/// </summary>
public static class ConfigurableTableComposer
{
    private const Unit Mm = Unit.Millimetre;

    public static void Compose(
        IContainer container,
        HprpTableLayoutModel model,
        object? boundModel = null,
        string? elementId = null,
        float? boxWidthMm = null)
    {
        var preset = model.Preset;
        var element = !string.IsNullOrWhiteSpace(elementId)
            ? elementId!
            : string.IsNullOrWhiteSpace(preset.Id) ? "table" : preset.Id;
        var fontSize = preset.Chrome?.FontSize is > 0 and < 48 ? preset.Chrome.FontSize.Value : HemosheetThaiUrStyle.BaseFontSize;
        var totalWeight = preset.RowMode.Trim().Equals(HprpTableRowModes.Freedom, StringComparison.OrdinalIgnoreCase)
            ? preset.Columns.Sum(c => Math.Max(0.1f, c.Weight))
            : preset.DateColumns.MonthWeight + preset.DateColumns.DayWeight + preset.Columns.Sum(c => Math.Max(0.1f, c.Weight));
        var g = new Geo(element, boxWidthMm is > 0 && totalWeight > 0 ? boxWidthMm.Value / totalWeight : null, fontSize);
        var chrome = preset.Chrome;
        var bw = BorderWidth(chrome);
        var rowMode = preset.RowMode.Trim().ToLowerInvariant();

        if (rowMode == HprpTableRowModes.Freedom)
        {
            ComposeFreedom(container, model, bw, chrome, boundModel, g);
            return;
        }

        if (rowMode == HprpTableRowModes.Matrix)
        {
            ComposeMatrix(container, chrome, boundModel);
            return;
        }

        var clip = HprpChrome.IsClipOverflow(chrome);
        container.Column(col =>
        {
            col.Item().Element(c => ComposeHeader(
                clip ? c.Height(model.HeaderHeightMm, Mm).MaxHeight(model.HeaderHeightMm, Mm) : c,
                model, bw, chrome, g));

            var grouped = model.Rows
                .GroupBy(r => r.GroupIndex)
                .OrderBy(g => g.Key);

            foreach (var group in grouped)
            {
                col.Item().Element(c => ComposeGroupBlock(
                    clip ? c.Height(model.BlockHeightMm, Mm).MaxHeight(model.BlockHeightMm, Mm) : c,
                    group.ToList(), model, bw, chrome, g));
            }
        });
    }

    private static void ComposeMatrix(
        IContainer container,
        HprpChrome? chrome,
        object? boundModel)
    {
        if (boundModel is Clinical05ProgressNoteChecklistReportViewModel checklist)
        {
            Clinical05ChecklistSections.ComposeChecklistGridSection(container, checklist, chrome);
            return;
        }

        container.Border(0.5f).Padding(2)
            .Text("Checklist matrix — bind clinical-05 checklist sample")
            .FontSize(8);
    }

    private static void ComposeHeader(
        IContainer container,
        HprpTableLayoutModel model,
        float bw,
        HprpChrome? chrome,
        Geo g)
    {
        var preset = model.Preset;
        var dateWeight = preset.DateColumns.MonthWeight + preset.DateColumns.DayWeight;
        var fill = HeaderFill(chrome);
        var style = HeaderTextStyle(chrome);

        container.Row(row =>
        {
            row.RelativeItem(dateWeight)
                .Border(bw)
                .Background(fill)
                .Height(model.HeaderHeightMm, Mm)
                .AlignMiddle()
                .AlignCenter()
                .FitText(model.HeaderLabels.FirstOrDefault() ?? "", style, g.Slot(model.HeaderHeightMm, dateWeight, 0, bold: true), new RenderSite(g.Element, "date", "header"));

            var dataHeaders = model.HeaderLabels.Skip(1).ToList();
            for (var i = 0; i < preset.Columns.Count; i++)
            {
                var label = i < dataHeaders.Count ? dataHeaders[i] : preset.Columns[i].Id;
                row.RelativeItem(Math.Max(0.1f, preset.Columns[i].Weight))
                    .Border(bw)
                    .Background(fill)
                    .Height(model.HeaderHeightMm, Mm)
                    .AlignMiddle()
                    .AlignCenter()
                    .FitText(label, style, g.Slot(model.HeaderHeightMm, preset.Columns[i].Weight, 0, bold: true), new RenderSite(g.Element, label, "header"));
            }
        });
    }

    private static void ComposeGroupBlock(
        IContainer container,
        IReadOnlyList<HprpTableRowModel> slots,
        HprpTableLayoutModel model,
        float bw,
        HprpChrome? chrome,
        Geo g)
    {
        var preset = model.Preset;
        var monthWeight = preset.DateColumns.MonthWeight;
        var dayWeight = preset.DateColumns.DayWeight;
        var rightWeight = dayWeight + preset.Columns.Sum(c => c.Weight);
        var groupLabel = slots.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.GroupLabel))?.GroupLabel ?? " ";

        container.Height(model.BlockHeightMm, Mm).Row(row =>
        {
            row.RelativeItem(monthWeight)
                .ExtendVertical()
                .Border(bw)
                .AlignMiddle()
                .AlignCenter()
                .PaddingHorizontal(0.5f)
                .Element(c => ComposeClippedText(c, groupLabel, BodyTextStyle(chrome, false), chrome, g.Slot(model.BlockHeightMm, monthWeight, 1f), new RenderSite(g.Element, "group", groupLabel)));

            row.RelativeItem(rightWeight)
                .ExtendVertical()
                .Column(entryCol =>
                {
                    foreach (var slot in slots.OrderBy(s => s.SlotIndex))
                    {
                        entryCol.Item()
                            .Height(model.SlotHeightMm, Mm)
                            .Element(c => ComposeEntryRow(c, slot, preset, bw, chrome, g, model.HeaderLabels, model.SlotHeightMm));
                    }
                });
        });
    }

    private static void ComposeEntryRow(
        IContainer container,
        HprpTableRowModel slot,
        ResolvedTablePreset preset,
        float bw,
        HprpChrome? chrome,
        Geo g,
        IReadOnlyList<string> headerLabels,
        float slotHeightMm)
    {
        var rowLabel = RowLabel(slot);
        var dayWeight = preset.DateColumns.DayWeight;
        var cells = slot.Cells;
        var dayCell = cells.Count > 0 ? cells[0] : new HprpTableCellModel { Text = " " };

        container.Row(row =>
        {
            row.RelativeItem(dayWeight)
                .Border(bw)
                .ExtendVertical()
                .PaddingHorizontal(1.2f)
                .AlignMiddle()
                .AlignCenter()
                .Element(c => ComposeClippedText(
                    c, dayCell.Text, BodyTextStyle(chrome, dayCell.Historical), chrome,
                    g.Slot(slotHeightMm, dayWeight, 2.4f),
                    new RenderSite(g.Element, ColumnLabel(headerLabels, 0, "date"), rowLabel)));

            for (var i = 0; i < preset.Columns.Count; i++)
            {
                var cellIndex = i + 1;
                var cell = cellIndex < cells.Count
                    ? cells[cellIndex]
                    : new HprpTableCellModel { Text = " " };
                var col = preset.Columns[i];
                var box = row.RelativeItem(Math.Max(0.1f, col.Weight))
                    .Border(bw)
                    .ExtendVertical()
                    .PaddingHorizontal(1.2f)
                    .AlignMiddle();

                if (col.Center)
                    box = box.AlignCenter();

                box.Element(c => ComposeClippedText(
                    c,
                    cell.Text,
                    BodyTextStyle(chrome, cell.Historical || col.IsLab && cell.Historical),
                    chrome,
                    g.Slot(slotHeightMm, col.Weight, 2.4f),
                    new RenderSite(g.Element, ColumnLabel(headerLabels, cellIndex, col.Id), rowLabel)));
            }
        });
    }


    /// <summary>
    /// Overflow-safe cell text: identical to a plain Text when it fits the slot, otherwise
    /// clamped with "…" and reported. With <see cref="HprpChrome.ClipOverflow"/> the
    /// <see cref="HprpChrome.CellMaxLines"/> cap also applies.
    /// </summary>
    private static void ComposeClippedText(
        IContainer container,
        string text,
        TextStyle style,
        HprpChrome? chrome,
        FitSlot slot,
        RenderSite site)
    {
        var maxLines = HprpChrome.IsClipOverflow(chrome) ? HprpChrome.ResolveCellMaxLines(chrome) : 0;
        // HEM-1074 (G): chrome.ellipsisByDesign — the clamp is the form's intended output, not an overflow to report.
        container.FitText(text, style, slot, chrome?.EllipsisByDesign == true ? null : site, maxLines);
    }

    /// <summary>Element id, mm per column-weight unit (null = box width unknown) and body font size.</summary>
    private sealed record Geo(string Element, float? UnitMm, float FontSize)
    {
        /// <summary>ThaiUrText styles use LineHeight(1), so a line is exactly one font size tall.</summary>
        public FitSlot Slot(float heightMm, float weight, float paddingMm, bool bold = false) =>
            FitSlot.FromMm(heightMm, FontSize, UnitMm is { } u ? u * Math.Max(0.1f, weight) - paddingMm : null, lineHeight: 1f, bold: bold);
    }

    private static string RowLabel(HprpTableRowModel slot) =>
        string.IsNullOrWhiteSpace(slot.GroupLabel)
            ? $"{slot.GroupIndex + 1}.{slot.SlotIndex + 1}"
            : $"{slot.GroupLabel} #{slot.SlotIndex + 1}";

    private static string ColumnLabel(IReadOnlyList<string> labels, int index, string fallback) =>
        index >= 0 && index < labels.Count && !string.IsNullOrWhiteSpace(labels[index])
            ? labels[index]
            : fallback;

    private static void ComposeFreedom(
        IContainer container,
        HprpTableLayoutModel model,
        float bw,
        HprpChrome? chrome,
        object? boundModel,
        Geo g)
    {
        if (IsDialysisUnitsHeader(chrome) && model.FillerHeightMm <= 0.05f)
        {
            // qe11: lay the ThaiUR dialysis table out as a QuestPDF table like ThaiUrHemosheetForm.DialysisTable,
            // so the row offsets accumulate the same way (a Column drifted ~0.00006 pt per row in float).
            container.Table(t =>
            {
                t.ColumnsDefinition(cd => cd.RelativeColumn());
                t.Cell().Element(c => ComposeFreedomHeader(c, model, bw, chrome, g));
                foreach (var row in model.Rows)
                {
                    t.Cell().Height(model.SlotHeightMm, Mm)
                        .Element(c => ComposeFreedomRow(c, row, model.Preset, bw, chrome, model.SlotHeightMm, boundModel, g, model.HeaderLabels));
                }
            });
            return;
        }

        container.Column(col =>
        {
            col.Item().Element(c => ComposeFreedomHeader(c, model, bw, chrome, g));
            foreach (var row in model.Rows)
            {
                col.Item().Height(model.SlotHeightMm, Mm)
                    .Element(c => ComposeFreedomRow(c, row, model.Preset, bw, chrome, model.SlotHeightMm, boundModel, g, model.HeaderLabels));
            }

            if (model.FillerHeightMm > 0.05f)
            {
                var mm = ResolveMmWidths(chrome, model.Preset.Columns.Count);
                var vertical = string.Equals(chrome?.RowBorders?.Trim(), "vertical", StringComparison.OrdinalIgnoreCase);
                col.Item().Height(model.FillerHeightMm, Mm).Row(r =>
                {
                    for (var i = 0; i < model.Preset.Columns.Count; i++)
                    {
                        var cell = WidthCell(r, model.Preset.Columns[i], mm, i);
                        if (vertical)
                            cell.BorderLeft(bw).BorderRight(bw);
                        else
                            cell.Border(bw);
                    }
                });
            }
        });
    }

    /// <summary>qe11 Phase 2: column widths in mm from <c>chrome.columnWidthsMm</c>, or null (use weights).</summary>
    private static float?[]? ResolveMmWidths(HprpChrome? chrome, int count)
    {
        var list = chrome?.ColumnWidthsMm;
        if (list is null || list.Count != count || count == 0)
            return null;
        var result = new float?[count];
        var sum = 0f;
        var stars = 0;
        for (var i = 0; i < count; i++)
        {
            var t = (list[i] ?? "").Trim();
            if (t == "*")
            {
                stars++;
                result[i] = null;
                continue;
            }

            if (!float.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mm) || mm <= 0)
                return null;
            result[i] = mm;
            sum += mm;
        }

        return sum > 0 && stars <= 1 ? result : null;
    }

    private static IContainer WidthCell(RowDescriptor row, HprpTableColumnDef col, float?[]? mm, int index)
    {
        if (mm is null)
            return row.RelativeItem(Math.Max(0.1f, col.Weight));
        return mm[index] is { } w ? row.ConstantItem(w, Mm) : row.RelativeItem();
    }

    private static bool IsDialysisUnitsHeader(HprpChrome? chrome) =>
        string.Equals(chrome?.HeaderStyle?.Trim(), "dialysis-units", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// qe11 Phase 2: ThaiUR dialysis header — title over unit per column; HDF groups ("Substitute (L/hr)")
    /// span consecutive columns with <c>headerGroup</c> and print a sub-header row. Mirrors
    /// ThaiUrHemosheetForm.DialysisTable.
    /// </summary>
    private static void ComposeDialysisUnitsHeader(
        IContainer container,
        HprpTableLayoutModel model,
        float bw,
        HprpChrome? chrome,
        Geo g)
    {
        var cols = model.Preset.Columns;
        var mm = ResolveMmWidths(chrome, cols.Count);
        var fill = HeaderFill(chrome);
        var h = chrome?.HeaderHeightMm is > 0 ? chrome.HeaderHeightMm.Value : model.HeaderHeightMm;
        var hasGroups = cols.Any(c => !string.IsNullOrWhiteSpace(c.HeaderGroup));
        var topH = hasGroups ? h * 0.55f : h;
        var subH = h * 0.45f;

        string Label(int i) => i < model.HeaderLabels.Count && !string.IsNullOrWhiteSpace(model.HeaderLabels[i])
            ? model.HeaderLabels[i]
            : cols[i].Title ?? cols[i].Id;

        void Cell(IContainer c, string title, string? unit, float height)
        {
            c.Border(bw).Background(fill).Height(height, Mm).AlignCenter().AlignMiddle().Column(cc =>
            {
                cc.Item().AlignCenter().FitText(title, ThaiUrText.DialysisBold, g.Slot(height, 1, 0, bold: true), new RenderSite(g.Element, title, "header"));
                if (!string.IsNullOrEmpty(unit))
                    cc.Item().AlignCenter().Text(unit).Style(ThaiUrText.DialysisUnit);
            });
        }

        // ThaiUR HDF group header: "Substitute (L/hr)" prints as a bold title over a unit line, like the C# form.
        void GroupCell(IContainer c, string group, float height)
        {
            var nl = group.IndexOf('\n');
            var open = group.IndexOf(" (", StringComparison.Ordinal);
            if (nl > 0)
                Cell(c, group[..nl].Trim(), group[(nl + 1)..].Trim(), height);
            else if (open > 0 && group.EndsWith(')'))
                Cell(c, group[..open], group[(open + 1)..], height);
            else
                Cell(c, group, null, height);
        }

        IContainer Sized(IContainer c, int from, int to)
        {
            if (mm is null)
                return c; // handled by caller
            if (Enumerable.Range(from, to - from + 1).All(i => mm[i] is not null))
                return c.Width(Enumerable.Range(from, to - from + 1).Sum(i => mm[i]!.Value), Mm);
            return c;
        }

        void Pass(IContainer target, bool sub) => target.Row(row =>
        {
            var i = 0;
            while (i < cols.Count)
            {
                var group = cols[i].HeaderGroup?.Trim();
                var j = i;
                if (!string.IsNullOrEmpty(group))
                {
                    while (j + 1 < cols.Count && string.Equals(cols[j + 1].HeaderGroup?.Trim(), group, StringComparison.Ordinal))
                        j++;
                }

                if (mm is null)
                {
                    var w = 0f;
                    for (var k = i; k <= j; k++)
                        w += Math.Max(0.1f, cols[k].Weight);
                    var cell = row.RelativeItem(w);
                    if (j == i)
                    {
                        var idx = i;
                        if (!sub)
                            cell.Element(c => Cell(c, Label(idx), cols[idx].Unit, h));
                    }
                    else
                    {
                        var from = i;
                        var to = j;
                        cell.Column(gc =>
                        {
                            if (!sub)
                            {
                                gc.Item().Element(c => GroupCell(c, group!, topH));
                                gc.Item().Height(subH, Mm);
                                return;
                            }
                            gc.Item().Height(topH, Mm);
                            gc.Item().Row(sr =>
                            {
                                for (var k = from; k <= to; k++)
                                {
                                    var kk = k;
                                    sr.RelativeItem(Math.Max(0.1f, cols[kk].Weight)).Border(bw).Background(fill)
                                        .Height(subH, Mm).AlignCenter().AlignMiddle()
                                        .Text(Label(kk)).Style(ThaiUrText.DialysisUnit);
                                }
                            });
                        });
                    }
                }
                else
                {
                    if (j == i)
                    {
                        var idx = i;
                        var cell = mm[idx] is { } cw ? row.ConstantItem(cw, Mm) : row.RelativeItem();
                        if (!sub)
                            cell.Element(c => Cell(c, Label(idx), cols[idx].Unit, h));
                    }
                    else
                    {
                        var from = i;
                        var to = j;
                        var allFixed = Enumerable.Range(from, to - from + 1).All(k => mm[k] is not null);
                        var cell = allFixed ? row.ConstantItem(Enumerable.Range(from, to - from + 1).Sum(k => mm[k]!.Value), Mm) : row.RelativeItem();
                        cell.Column(gc =>
                        {
                            if (!sub)
                            {
                                gc.Item().Element(c => GroupCell(c, group!, topH));
                                gc.Item().Height(subH, Mm);
                                return;
                            }
                            gc.Item().Height(topH, Mm);
                            gc.Item().Row(sr =>
                            {
                                for (var k = from; k <= to; k++)
                                {
                                    var kk = k;
                                    var sc = mm[kk] is { } sw ? sr.ConstantItem(sw, Mm) : sr.RelativeItem();
                                    sc.Border(bw).Background(fill).Height(subH, Mm).AlignCenter().AlignMiddle()
                                        .Text(Label(kk)).Style(ThaiUrText.DialysisUnit);
                                }
                            });
                        });
                    }
                }

                i = j + 1;
            }
        });

        if (!hasGroups)
        {
            Pass(container, false);
            return;
        }

        // qe11: the C# table draws the HDF sub-headers (total / rate) after the whole first header row
        // (Note included), so they go on a layer drawn after it - same positions, same text order.
        container.Layers(l =>
        {
            l.PrimaryLayer().Element(c => Pass(c, false));
            l.Layer().Element(c => Pass(c, true));
        });
    }

    private static void ComposeFreedomHeader(
        IContainer container,
        HprpTableLayoutModel model,
        float bw,
        HprpChrome? chrome,
        Geo g)
    {
        if (IsDialysisUnitsHeader(chrome))
        {
            ComposeDialysisUnitsHeader(container, model, bw, chrome, g);
            return;
        }

        var mm = ResolveMmWidths(chrome, model.Preset.Columns.Count);
        var fill = HeaderFill(chrome);
        var style = HeaderTextStyle(chrome);
        container.Row(row =>
        {
            foreach (var col in model.Preset.Columns)
            {
                var idx = model.Preset.Columns.ToList().IndexOf(col);
                var label = idx >= 0 && idx < model.HeaderLabels.Count
                    ? model.HeaderLabels[idx]
                    : col.Title ?? col.Id;
                WidthCell(row, col, mm, idx)
                    .Border(bw)
                    .Background(fill)
                    .Height(model.HeaderHeightMm, Mm)
                    .AlignMiddle()
                    .AlignCenter()
                    .FitText(label, style, g.Slot(model.HeaderHeightMm, col.Weight, 0, bold: true), new RenderSite(g.Element, label, "header"));
            }
        });
    }

    private static void ComposeFreedomRow(
        IContainer container,
        HprpTableRowModel row,
        ResolvedTablePreset preset,
        float bw,
        HprpChrome? chrome,
        float slotHeightMm,
        object? boundModel,
        Geo g,
        IReadOnlyList<string> headerLabels)
    {
        var bands = HprpChrome.ResolveBandWeights(
            chrome?.BandWeights,
            Clinical05SoapTableSection.DefaultSoapBandWeights);
        var sessions = boundModel is Clinical05ProgressNoteReportViewModel soapVm
            ? soapVm.Sessions
            : null;
        var mm = ResolveMmWidths(chrome, preset.Columns.Count);

        container.Row(r =>
        {
            for (var i = 0; i < preset.Columns.Count; i++)
            {
                var cell = i < row.Cells.Count ? row.Cells[i] : new HprpTableCellModel { Text = " " };
                var col = preset.Columns[i];
                var kind = (col.CellKind ?? HprpTableCellKinds.Text).Trim();

                if (string.Equals(kind, HprpTableCellKinds.SoapProgress, StringComparison.OrdinalIgnoreCase))
                {
                    Clinical05SoapSession? session = null;
                    if (sessions is not null && row.SlotIndex >= 0 && row.SlotIndex < sessions.Count)
                        session = sessions[row.SlotIndex];

                    WidthCell(r, col, mm, i)
                        .Element(c => Clinical05SoapTableSection.ComposeProgressCell(
                            c,
                            session,
                            slotHeightMm,
                            bw,
                            bands));
                    continue;
                }

                var cellBox = WidthCell(r, col, mm, i);
                // qe11: chrome.rowBorders = "vertical" — body cells keep only their side rules
                // (ThaiUR medication rows have no horizontal rules between them).
                cellBox = string.Equals(chrome?.RowBorders?.Trim(), "vertical", StringComparison.OrdinalIgnoreCase)
                    ? cellBox.BorderLeft(bw).BorderRight(bw)
                    : cellBox.Border(bw);
                // qe11: chrome.padLeftPt — left indent (pt) of left-aligned body text (ThaiUR nursing /
                // medication cells indent 1 pt like ThaiUrText.ValueBlank). Centred columns keep the
                // symmetric 1.2 pt so their centre does not move.
                // With chrome.padLeftPt set (ThaiUR element tables) the C# cells are mirrored exactly:
                // left-aligned text gets padLeftPt / padRightPt (default 1.2), centred values no padding
                // (ThaiUrText.ValueCentered and the dialysis value cells), so they wrap / centre the same.
                var cellPad = chrome?.PadLeftPt is >= 0 and <= 72;
                var padLeft = cellPad ? (col.Center ? 0f : chrome!.PadLeftPt!.Value) : 1.2f;
                var padRight = cellPad ? (col.Center ? 0f : chrome!.PadRightPt is >= 0 and <= 72 ? chrome.PadRightPt.Value : 1.2f) : 1.2f;
                var box = cellBox
                    .ExtendVertical()
                    .PaddingLeft(padLeft)
                    .PaddingRight(padRight);
                // qe11: chrome.cellVAlign = "middle" centres body text (ThaiUR dialysis / nursing cells).
                box = string.Equals(chrome?.CellVAlign?.Trim(), "middle", StringComparison.OrdinalIgnoreCase)
                    ? box.AlignMiddle()
                    : box.AlignTop();
                if (col.Center)
                    box = box.AlignCenter();
                box.FitText(
                    cell.Text,
                    BodyTextStyle(chrome, cell.Historical),
                    g.Slot(slotHeightMm, col.Weight, 2.4f),
                    // HEM-1074 (G): chrome.ellipsisByDesign — a clamp the form intends is not reported.
                    chrome?.EllipsisByDesign == true ? null : new RenderSite(g.Element, ColumnLabel(headerLabels, i, col.Id), RowLabel(row)));
            }
        });
    }

    private static float BorderWidth(HprpChrome? chrome) =>
        string.IsNullOrWhiteSpace(chrome?.Border)
            ? HemosheetThaiUrStyle.BorderWidth
            : HprpChrome.ResolveBorderWidth(chrome);

    private static string HeaderFill(HprpChrome? chrome) =>
        HprpChrome.FileHeaderFillOrNull(chrome)
        ?? ReportSectionHeaderChrome.Resolve(HemosheetThaiUrStyle.HeaderBackground);

    private static TextStyle HeaderTextStyle(HprpChrome? chrome)
    {
        var style = ThaiUrText.Bold;
        return chrome?.FontSize is > 0 and < 48 ? style.FontSize(chrome.FontSize.Value) : style;
    }

    private static TextStyle BodyTextStyle(HprpChrome? chrome, bool historical)
    {
        var style = historical ? ThaiUrText.Historical : ThaiUrText.Base;
        return chrome?.FontSize is > 0 and < 48 ? style.FontSize(chrome.FontSize.Value) : style;
    }
}
