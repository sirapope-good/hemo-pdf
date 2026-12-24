using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Context;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Models.Preview;
using Hemo.Pdf.Core.Rendering;
using Hemo.Pdf.Sections.Helpers;
using Hemo.Pdf.Sections.ThaiUr;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Layouts.Designer;

/// <summary>
/// Draws a designer <c>data-grid</c> as fixed-height rows.
/// QuestPDF <c>Table</c> paginates and is skipped inside a Layer box — Studio HTML
/// still shows the grid while the PDF comes out blank.
/// Cells are overflow-safe (<see cref="PdfFitText"/>): a long value is clamped with
/// "…" and reported instead of silently pushing the remaining rows out of the box.
/// <c>chrome.cellMaxLines</c> additionally caps body cells when set.
/// </summary>
public static class DesignerDataGridComposer
{
    private const Unit Mm = Unit.Millimetre;
    private const float DefaultRowMm = 6.5f;

    public static void Compose(
        IContainer container,
        DataGridReportBlock grid,
        HprpChrome? chrome,
        PdfReportContext context,
        string? elementId = null,
        float? boxHeightMm = null,
        float? boxWidthMm = null)
    {
        var columnCount = grid.Columns.Count;
        if (columnCount == 0)
            return;

        var weights = grid.ColumnWeights.Count == columnCount
            ? grid.ColumnWeights
            : HprpDataGridColumnPlan.Resolve(chrome?.ColumnWidths, columnCount);
        var border = HprpChrome.ResolveBorderWidth(chrome);
        var headerFill = HprpChrome.ResolveHeaderFill(
            chrome,
            context,
            HemosheetThaiUrStyle.HeaderBackground);
        var fontSize = HprpChrome.ResolveFontSize(
            chrome,
            context.DefaultFontSize ?? PdfStyleDefaults.Body.DataFontSize);
        var rowH = chrome?.RowHeightMm is > 0 ? chrome.RowHeightMm.Value : DefaultRowMm;
        var headerH = chrome?.HeaderHeightMm is > 0 ? chrome.HeaderHeightMm.Value : rowH;
        var maxLines = chrome?.CellMaxLines is > 0 ? chrome.CellMaxLines.Value : 0;
        var element = string.IsNullOrWhiteSpace(elementId) ? "data-grid" : elementId!;
        var rowOffset = chrome?.RowFrom is > 0 ? chrome.RowFrom.Value : 0;

        var bodyStyle = TextStyle.Default
            .FontFamily(PdfStyleDefaults.Body.DataFontFamily)
            .FontSize(fontSize);
        var headerStyle = bodyStyle.SemiBold();
        var widths = CellWidthsMm(weights, columnCount, boxWidthMm);

        var rows = grid.Rows.ToList();
        var visible = rows.Count;
        var hidden = 0;
        if (boxHeightMm is > 0 && rows.Count > 0 && headerH + rows.Count * rowH > boxHeightMm.Value + 0.5f)
        {
            // More rows than the box can hold: keep a marker row instead of losing them silently.
            var fit = Math.Max(0, (int)Math.Floor((boxHeightMm.Value - headerH + 0.01f) / rowH));
            visible = Math.Max(0, fit - 1);
            hidden = rows.Count - visible;
        }

        // Studio sets the <table> to the full box height and gives the header and every row the same
        // rowHeightMm, so the browser shares any extra box height equally: scale header and rows by the
        // same factor to fill the box (grid kept its authored box.hMm because all rows fit).
        var drawHeaderH = headerH;
        var drawRowH = rowH;
        if (hidden == 0 && boxHeightMm is > 0 && rows.Count > 0)
        {
            var naturalH = headerH + rows.Count * rowH;
            if (boxHeightMm.Value > naturalH + 0.01f && naturalH > 0)
            {
                var k = boxHeightMm.Value / naturalH;
                drawHeaderH = headerH * k;
                drawRowH = rowH * k;
            }
        }

        var headerSlots = widths.Select(w => FitSlot.FromMm(drawHeaderH, fontSize, w, bold: true)).ToArray();
        var bodySlots = widths.Select(w => FitSlot.FromMm(drawRowH, fontSize, w)).ToArray();

        container.Column(col =>
        {
            col.Item()
                .Height(drawHeaderH, Mm)
                .Element(c => DrawRow(c, grid.Columns, grid.Columns, weights, border, headerFill, headerStyle, headerSlots, 0, element, rowLabel: "header"));

            for (var r = 0; r < visible; r++)
            {
                var row = rows[r];
                var cells = new string[columnCount];
                for (var i = 0; i < columnCount; i++)
                    cells[i] = i < row.Count ? row[i] ?? "" : "";

                var rowLabel = (rowOffset + r + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                col.Item()
                    .Height(drawRowH, Mm)
                    .Element(c => DrawRow(c, cells, grid.Columns, weights, border, background: null, bodyStyle, bodySlots, maxLines, element, rowLabel));
            }

            if (hidden > 0 && boxHeightMm.Value - headerH - visible * rowH >= rowH - 0.01f)
            {
                RenderWarnings.Report(
                    RenderWarnings.KindRowsHidden,
                    new RenderSite(element, null, $"{rowOffset + visible + 1}-{rowOffset + rows.Count}"),
                    $"{hidden} rows not shown");
                col.Item()
                    .Height(rowH, Mm)
                    .Border(border)
                    .PaddingHorizontal(0.6f)
                    .AlignMiddle()
                    .Text($"… +{hidden} rows not shown")
                    .Style(bodyStyle.Italic());
            }
            else if (hidden > 0)
            {
                RenderWarnings.Report(
                    RenderWarnings.KindRowsHidden,
                    new RenderSite(element, null, $"{rowOffset + visible + 1}-{rowOffset + rows.Count}"),
                    $"{hidden} rows not shown");
            }
        });
    }

    private static void DrawRow(
        IContainer container,
        IReadOnlyList<string> cells,
        IReadOnlyList<string> columns,
        IReadOnlyList<float> weights,
        float border,
        string? background,
        TextStyle style,
        IReadOnlyList<FitSlot> slots,
        int maxLines,
        string element,
        string rowLabel)
    {
        container.Row(row =>
        {
            for (var i = 0; i < cells.Count; i++)
            {
                var weight = i < weights.Count ? Math.Max(0.1f, weights[i]) : 1f;
                var cell = row.RelativeItem(weight).Border(border);
                if (!string.IsNullOrWhiteSpace(background))
                    cell = cell.Background(background);

                var column = i < columns.Count && !string.IsNullOrWhiteSpace(columns[i])
                    ? columns[i]
                    : $"#{i + 1}";
                if (PdfTickMark.IsTick(cells[i]))
                {
                    // Font-independent tick (Sarabun has no ✓ glyph → tofu square on Linux).
                    PdfTickMark.Render(cell.PaddingVertical(0.3f, Unit.Millimetre));
                    continue;
                }

                cell
                    .PaddingHorizontal(0.6f)
                    .AlignMiddle()
                    .FitText(cells[i] ?? "", style, slots[Math.Min(i, slots.Count - 1)], new RenderSite(element, column, rowLabel), maxLines);
            }
        });
    }

    /// <summary>Text width per column (mm): box share minus 2 × 0.6 mm padding; null when the box width is unknown.</summary>
    private static float?[] CellWidthsMm(IReadOnlyList<float> weights, int columnCount, float? boxWidthMm)
    {
        var result = new float?[Math.Max(1, columnCount)];
        if (boxWidthMm is not > 0)
            return result;
        var w = Enumerable.Range(0, columnCount).Select(i => i < weights.Count ? Math.Max(0.1f, weights[i]) : 1f).ToArray();
        var total = w.Sum();
        for (var i = 0; i < columnCount; i++)
            result[i] = boxWidthMm.Value * w[i] / total - 1.2f;
        return result;
    }
}
