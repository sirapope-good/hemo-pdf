using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Context;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Models.Preview;
using Hemo.Pdf.Sections.ThaiUr;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Layouts.Designer;

/// <summary>
/// Draws a designer <c>data-grid</c> as fixed-height rows.
/// QuestPDF <c>Table</c> paginates and is skipped inside a Layer box — Studio HTML
/// still shows the grid while the PDF comes out blank.
/// </summary>
public static class DesignerDataGridComposer
{
    private const Unit Mm = Unit.Millimetre;
    private const float DefaultRowMm = 6.5f;

    public static void Compose(
        IContainer container,
        DataGridReportBlock grid,
        HprpChrome? chrome,
        PdfReportContext context)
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

        container.Column(col =>
        {
            col.Item()
                .Height(headerH, Mm)
                .Element(c => DrawRow(c, grid.Columns, weights, border, headerFill, fontSize, bold: true));

            foreach (var row in grid.Rows)
            {
                var cells = new string[columnCount];
                for (var i = 0; i < columnCount; i++)
                    cells[i] = i < row.Count ? row[i] ?? "" : "";

                col.Item()
                    .Height(rowH, Mm)
                    .Element(c => DrawRow(c, cells, weights, border, background: null, fontSize, bold: false));
            }
        });
    }

    private static void DrawRow(
        IContainer container,
        IReadOnlyList<string> cells,
        IReadOnlyList<float> weights,
        float border,
        string? background,
        float fontSize,
        bool bold)
    {
        container.Row(row =>
        {
            for (var i = 0; i < cells.Count; i++)
            {
                var weight = i < weights.Count ? Math.Max(0.1f, weights[i]) : 1f;
                var cell = row.RelativeItem(weight).Border(border);
                if (!string.IsNullOrWhiteSpace(background))
                    cell = cell.Background(background);

                var text = cell
                    .PaddingHorizontal(0.6f)
                    .AlignMiddle()
                    .Text(cells[i] ?? "")
                    .FontFamily(PdfStyleDefaults.Body.DataFontFamily)
                    .FontSize(fontSize);
                if (bold)
                    text.SemiBold();
            }
        });
    }
}
