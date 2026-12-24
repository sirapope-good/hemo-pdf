using System.Text.Json;
using Hemo.Pdf.Core.Hprp.Header;
using Hemo.Pdf.Core.Hprp.Library;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Core.Rendering;

namespace Hemo.Pdf.Layouts.Designer;

/// <summary>
/// Review fix 2: a bind whose path is not in the report data prints a blank cell and nobody noticed.
/// While a preview collects <see cref="RenderWarnings"/>, every bind an element prints is checked against
/// the data it is printed with and reported as <see cref="RenderWarnings.KindBindMissing"/>
/// (element = element id, column = where in the element, text = the bind path).
/// Present-but-null values are not reported (a blank there is real data). No-op outside a preview scope.
/// </summary>
public static class DesignerBindWarnings
{
    public static void Report(HprpDesignerElement element, JsonElement? data, HprpHeaderPreset? headerPreset = null)
    {
        if (!RenderWarnings.Active || data is not { ValueKind: JsonValueKind.Object } root)
            return;

        var id = string.IsNullOrWhiteSpace(element.Id) ? element.Type ?? "?" : element.Id;
        Check(root, id, "bind", element.Bind);
        Check(root, id, "bindRows", element.BindRows);
        Check(root, id, "columnHeadersBind", element.ColumnHeadersBind);
        Check(root, id, "bindParagraphs", element.BindParagraphs);

        if (element.Items is { } items)
        {
            for (var i = 0; i < items.Count; i++)
            {
                Check(root, id, Where("items", i, items[i].Label), items[i].Bind);
                Check(root, id, Where("items", i, items[i].Label2), items[i].Bind2);
            }
        }

        if (element.Segments is { } segments)
        {
            for (var i = 0; i < segments.Count; i++)
                Check(root, id, Where("segments", i, segments[i].Label), segments[i].Bind);
        }

        if (headerPreset is not null)
        {
            foreach (var (where, bind) in HprpHeaderLayoutEngine.BoundPaths(headerPreset, element.BottomMode))
                Check(root, id, where, bind);
        }
    }

    /// <summary>Data-grid bind that produced no columns ("Missing data-grid bind" on the page).</summary>
    public static void ReportMissingGrid(HprpDesignerElement element)
    {
        if (!RenderWarnings.Active)
            return;
        var id = string.IsNullOrWhiteSpace(element.Id) ? "data-grid" : element.Id;
        RenderWarnings.Report(
            RenderWarnings.KindBindMissing,
            new RenderSite(id, "bindRows"),
            string.IsNullOrWhiteSpace(element.BindRows) ? "(no bindRows)" : element.BindRows);
    }

    /// <summary>
    /// <c>chrome.columnWidths</c> with a count that is neither the column count nor the two-token
    /// "first column + the rest" shorthand (e.g. <c>["3","*"]</c>): extra widths are silently ignored.
    /// </summary>
    public static void ReportColumnWidths(HprpDesignerElement element, int columnCount)
    {
        if (!RenderWarnings.Active || columnCount <= 0)
            return;
        var widths = element.Chrome?.ColumnWidths;
        if (widths is not { Count: > 0 } || widths.Count == columnCount || widths.Count == 2)
            return;
        var id = string.IsNullOrWhiteSpace(element.Id) ? "data-grid" : element.Id;
        RenderWarnings.Report(
            RenderWarnings.KindColumnWidthsMismatch,
            new RenderSite(id, "columnWidths"),
            $"{widths.Count} widths for {columnCount} columns");
    }

    private static string Where(string list, int index, string? label) =>
        string.IsNullOrWhiteSpace(label) ? $"{list}[{index}]" : $"{list}[{index}] {label.Trim()}";

    private static void Check(JsonElement root, string id, string where, string? bind)
    {
        if (string.IsNullOrWhiteSpace(bind))
            return;
        if (HprpReferenceValidator.Resolves(root, bind) == false)
            RenderWarnings.Report(RenderWarnings.KindBindMissing, new RenderSite(id, where), bind.Trim());
    }
}
