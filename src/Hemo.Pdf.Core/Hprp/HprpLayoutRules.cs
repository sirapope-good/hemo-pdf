using System.Text.Json.Serialization;
using Hemo.Pdf.Core.Hprp.Table;

namespace Hemo.Pdf.Core.Hprp;

/// <summary>One problem that would break (or silently change) a designer print, named by element/column.</summary>
public sealed class HprpLayoutIssue
{
    [JsonPropertyName("code")]
    public required string Code { get; init; }

    [JsonPropertyName("elementId")]
    public string? ElementId { get; init; }

    [JsonPropertyName("column")]
    public string? Column { get; init; }

    /// <summary>English, for logs / API clients.</summary>
    [JsonPropertyName("message")]
    public required string Message { get; init; }

    /// <summary>Plain Thai shown in Studio next to Save.</summary>
    [JsonPropertyName("messageTh")]
    public required string MessageTh { get; init; }
}

public static class HprpLayoutIssueCodes
{
    public const string DuplicateColumn = "duplicate-column";
    public const string BindingMissingColumn = "binding-missing-column";
    public const string RenderFailed = "render-failed";

    /// <summary>HEM-1074: clinical-03 dialysis table does not have 12 (HD) / 14 (HDF) positional columns c0..cN.</summary>
    public const string DialysisColumnCount = "dialysis-column-count";

    /// <summary>HEM-1074: dialysis column keys must be c0..cN in order (cells are positional).</summary>
    public const string DialysisColumnKey = "dialysis-column-key";

    /// <summary>HEM-1074: a dialysis cell binding (…Rows[].cK) targets a column other than cK.</summary>
    public const string DialysisBindingPosition = "dialysis-binding-position";
}

/// <summary>
/// Phase 4.5 save-guard rules for designer layouts that <see cref="HprpValidator"/> (structure only) cannot see:
/// duplicate column keys in a config-table and bindings that point at a column the table does not have.
/// </summary>
public static class HprpLayoutRules
{
    /// <summary>Binding columns that are date parts, not table columns.</summary>
    private static readonly HashSet<string> DatePartColumns = new(StringComparer.OrdinalIgnoreCase) { "day", "month" };

    public static IReadOnlyList<HprpLayoutIssue> Check(
        HprpLayout layout,
        Func<string, HprpTablePreset?>? presetLookup = null)
    {
        var issues = new List<HprpLayoutIssue>();
        foreach (var element in layout.Elements ?? [])
            CheckElement(element, presetLookup, issues);
        return issues;
    }

    private static void CheckElement(
        HprpDesignerElement element,
        Func<string, HprpTablePreset?>? presetLookup,
        List<HprpLayoutIssue> issues)
    {
        if (string.Equals(element.Type, HprpDesignerElementTypes.ConfigTable, StringComparison.OrdinalIgnoreCase))
            CheckConfigTable(element, presetLookup, issues);

        foreach (var child in element.Children ?? [])
            CheckElement(child, presetLookup, issues);
    }

    private static void CheckConfigTable(
        HprpDesignerElement element,
        Func<string, HprpTablePreset?>? presetLookup,
        List<HprpLayoutIssue> issues)
    {
        var elementId = string.IsNullOrWhiteSpace(element.Id) ? "(no id)" : element.Id;
        var baseColumns = element.TablePreset?.Columns;
        if (baseColumns is null && !string.IsNullOrWhiteSpace(element.PresetId) && presetLookup is not null)
            baseColumns = presetLookup(element.PresetId!)?.Columns;

        ReportDuplicates(elementId, baseColumns, issues);
        ReportDuplicates(elementId, element.ColumnOverrides, issues);

        if (baseColumns is null)
            return; // unknown preset: HprpReferenceValidator reports the missing library item.

        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in baseColumns.Concat(element.ColumnOverrides ?? []))
            if (!string.IsNullOrWhiteSpace(c.Id))
                known.Add(c.Id.Trim());

        foreach (var b in element.Bindings ?? [])
        {
            var isCellContext = string.Equals(b.Context, HprpTableBindingContexts.Entry, StringComparison.OrdinalIgnoreCase)
                || string.Equals(b.Context, HprpTableBindingContexts.FreedomRow, StringComparison.OrdinalIgnoreCase);
            if (!isCellContext || string.IsNullOrWhiteSpace(b.Column))
                continue;
            var column = b.Column.Trim();
            if (known.Contains(column) || DatePartColumns.Contains(column))
                continue;
            issues.Add(new HprpLayoutIssue
            {
                Code = HprpLayoutIssueCodes.BindingMissingColumn,
                ElementId = elementId,
                Column = column,
                Message = $"Table '{elementId}': binding '{b.Path}' targets column '{column}', which the table does not have.",
                MessageTh = $"ตาราง '{elementId}': ข้อมูล '{b.Path}' ถูกผูกกับคอลัมน์ '{column}' ซึ่งไม่มีในตาราง — เพิ่มคอลัมน์ key นี้ หรือลบการผูกข้อมูลนี้",
            });
        }
    }

    private static void ReportDuplicates(
        string elementId,
        IReadOnlyList<HprpTableColumnDef>? columns,
        List<HprpLayoutIssue> issues)
    {
        if (columns is null)
            return;
        var duplicates = columns
            .Where(c => !string.IsNullOrWhiteSpace(c.Id))
            .GroupBy(c => c.Id.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key);
        foreach (var key in duplicates)
        {
            if (issues.Any(i => i.Code == HprpLayoutIssueCodes.DuplicateColumn && i.ElementId == elementId
                    && string.Equals(i.Column, key, StringComparison.OrdinalIgnoreCase)))
                continue;
            issues.Add(new HprpLayoutIssue
            {
                Code = HprpLayoutIssueCodes.DuplicateColumn,
                ElementId = elementId,
                Column = key,
                Message = $"Table '{elementId}': column key '{key}' is used more than once. Each column needs a unique key.",
                MessageTh = $"ตาราง '{elementId}': key คอลัมน์ '{key}' ซ้ำกัน — แต่ละคอลัมน์ต้องมี key ไม่ซ้ำ (แก้ช่องที่ 2 ของคอลัมน์ที่เพิ่มใหม่)",
            });
        }
    }
}

/// <summary>Wraps a failure while composing one designer element so callers can name the element.</summary>
public sealed class HprpElementRenderException : Exception
{
    public HprpElementRenderException(string elementId, string? elementType, Exception inner)
        : base($"Designer element '{elementId}' ({elementType}) failed to render: {inner.GetType().Name}: {inner.Message}", inner)
    {
        ElementId = elementId;
        ElementType = elementType;
    }

    public string ElementId { get; }
    public string? ElementType { get; }
}
