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
        container.FitText(text, style, slot, site, maxLines);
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
        container.Column(col =>
        {
            col.Item().Element(c => ComposeFreedomHeader(c, model, bw, chrome, g));
            foreach (var row in model.Rows)
            {
                col.Item().Height(model.SlotHeightMm, Mm)
                    .Element(c => ComposeFreedomRow(c, row, model.Preset, bw, chrome, model.SlotHeightMm, boundModel, g, model.HeaderLabels));
            }
        });
    }

    private static void ComposeFreedomHeader(
        IContainer container,
        HprpTableLayoutModel model,
        float bw,
        HprpChrome? chrome,
        Geo g)
    {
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
                row.RelativeItem(Math.Max(0.1f, col.Weight))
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

                    r.RelativeItem(Math.Max(0.1f, col.Weight))
                        .Element(c => Clinical05SoapTableSection.ComposeProgressCell(
                            c,
                            session,
                            slotHeightMm,
                            bw,
                            bands));
                    continue;
                }

                var box = r.RelativeItem(Math.Max(0.1f, col.Weight))
                    .Border(bw)
                    .ExtendVertical()
                    .PaddingHorizontal(1.2f)
                    .AlignTop();
                if (col.Center)
                    box = box.AlignCenter();
                box.FitText(
                    cell.Text,
                    BodyTextStyle(chrome, cell.Historical),
                    g.Slot(slotHeightMm, col.Weight, 2.4f),
                    new RenderSite(g.Element, ColumnLabel(headerLabels, i, col.Id), RowLabel(row)));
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
