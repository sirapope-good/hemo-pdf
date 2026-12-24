using System.Text.Json;
using Hemo.Pdf.Core.Hprp.Table;

namespace Hemo.Pdf.Core.Hprp;

/// <summary>
/// Fits a designer <c>data-grid</c> into remaining page height by setting
/// <c>chrome.rowFrom</c> / <c>rowCount</c>. Continuation keeps the column header.
/// </summary>
public static class HprpDesignerDataGridSplit
{
    public const float DefaultRowHeightMm = 6.5f;

    public static bool IsDataGrid(HprpDesignerElement element) =>
        string.Equals(element.Type, HprpDesignerElementTypes.DataGrid, StringComparison.OrdinalIgnoreCase);

    public static (HprpDesignerElement Fitted, HprpDesignerElement? Leftover) Fit(
        HprpDesignerElement element,
        JsonElement? data,
        float remainingMm)
    {
        if (!IsDataGrid(element))
            return (element, null);

        var from = element.Chrome?.RowFrom ?? 0;
        if (from < 0)
            from = 0;

        var total = CountBoundRows(element, data);
        var remainingRows = Math.Max(0, total - from);
        if (element.Chrome?.RowCount is >= 0)
            remainingRows = Math.Min(remainingRows, element.Chrome.RowCount.Value);

        var rowH = element.Chrome?.RowHeightMm is > 0
            ? element.Chrome.RowHeightMm.Value
            : DefaultRowHeightMm;
        var headerH = element.Chrome?.HeaderHeightMm is > 0
            ? element.Chrome.HeaderHeightMm.Value
            : rowH;

        if (remainingRows == 0)
        {
            var emptyH = Math.Max(headerH, MinBlockH);
            return (WithWindow(element, from, 0, emptyH), null);
        }

        var availForRows = remainingMm - headerH;
        var fitCount = remainingRows;
        if (availForRows < rowH)
            fitCount = remainingMm >= headerH + rowH * 0.5f ? 1 : 1;
        else
            fitCount = Math.Min(remainingRows, Math.Max(1, (int)Math.Floor((availForRows + 0.01f) / rowH)));

        var fittedH = headerH + fitCount * rowH;
        if (fitCount >= remainingRows)
        {
            // All remaining rows fit: keep the authored box height (capped at the space left on the page)
            // instead of shrinking to the rows, so preview/print matches Studio, which draws the grid at box.hMm
            // and stretches the rows to fill it (clinical-06 Medication Record).
            // (never below the rows themselves when the page is already too short for them).
            var keptH = remainingMm > fittedH
                ? Math.Min(remainingMm, Math.Max(fittedH, element.Box.HMm))
                : fittedH;
            return (WithWindow(element, from, fitCount, keptH), null);
        }

        var fitted = WithWindow(element, from, fitCount, fittedH);

        var leftCount = remainingRows - fitCount;
        var leftoverH = headerH + leftCount * rowH;
        var leftover = WithWindow(element, from + fitCount, leftCount, leftoverH);
        return (fitted, leftover);
    }

    public static int CountBoundRows(HprpDesignerElement element, JsonElement? data)
    {
        var table = HprpJsonPath.Select(data, element.BindRows);
        if (table is null || table.Value.ValueKind != JsonValueKind.Array)
            return 0;

        return table.Value.GetArrayLength();
    }

    private static HprpDesignerElement WithWindow(
        HprpDesignerElement element,
        int rowFrom,
        int rowCount,
        float heightMm)
    {
        var chrome = element.Chrome ?? new HprpChrome();
        var sliced = new HprpChrome
        {
            HeaderFill = chrome.HeaderFill,
            Border = chrome.Border,
            FontSize = chrome.FontSize,
            ClipOverflow = chrome.ClipOverflow,
            CellMaxLines = chrome.CellMaxLines,
            RowHeightMm = chrome.RowHeightMm,
            ColumnWidths = chrome.ColumnWidths,
            BandWeights = chrome.BandWeights,
            HeaderHeightMm = chrome.HeaderHeightMm,
            HeaderAlign = chrome.HeaderAlign,
            HeaderPaddingMm = chrome.HeaderPaddingMm,
            ContentMode = chrome.ContentMode,
            ParagraphFrom = chrome.ParagraphFrom,
            ParagraphCount = chrome.ParagraphCount,
            RowFrom = rowFrom,
            RowCount = rowCount,
            VAlign = chrome.VAlign,
        };

        return element
            .WithChrome(sliced)
            .WithBox(new HprpDesignerBox
            {
                XMm = element.Box.XMm,
                YMm = element.Box.YMm,
                WMm = element.Box.WMm,
                HMm = heightMm,
            });
    }

    private const float MinBlockH = 4f;
}
