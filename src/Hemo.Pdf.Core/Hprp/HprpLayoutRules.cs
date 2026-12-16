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

        CheckDialysisColumns(element, elementId, baseColumns, issues);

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

    /// <summary>Row source of the clinical-03 dialysis tables (cells come from HemosheetDialysisColumns.CellValues).</summary>
    private static readonly (string RowsSuffix, string Mode, int Columns)[] DialysisTables =
    [
        ("dialysis.hdRows", "HD", 12),
        ("dialysis.hdfRows", "HDF", 14),
    ];

    /// <summary>
    /// HEM-1074 guardrail: the dialysis record cells are positional (c0..cN from <c>HemosheetDialysisColumns</c>),
    /// so a table bound to <c>…dialysis.hdRows</c> needs exactly 12 columns and one bound to <c>…dialysis.hdfRows</c>
    /// exactly 14, keyed c0..cN in order, each cell binding <c>…Rows[].cK</c> on column cK. Titles, units and widths
    /// stay free to edit. Otherwise data would silently shift or disappear at print time.
    /// </summary>
    private static void CheckDialysisColumns(
        HprpDesignerElement element,
        string elementId,
        IReadOnlyList<HprpTableColumnDef> baseColumns,
        List<HprpLayoutIssue> issues)
    {
        var spec = DialysisSpec(element);
        if (spec is null)
            return;
        var (rows, mode, expected) = spec.Value;

        var ids = new List<string>();
        foreach (var c in baseColumns.Concat(element.ColumnOverrides ?? []))
        {
            var id = (c.Id ?? "").Trim();
            if (id.Length > 0 && !ids.Contains(id, StringComparer.OrdinalIgnoreCase))
                ids.Add(id);
        }

        if (ids.Count != expected)
        {
            issues.Add(new HprpLayoutIssue
            {
                Code = HprpLayoutIssueCodes.DialysisColumnCount,
                ElementId = elementId,
                Message = $"Dialysis table '{elementId}' ({mode}) has {ids.Count} columns; it needs exactly {expected} (c0..c{expected - 1}). Rename titles instead of adding or removing columns.",
                MessageTh = $"ตาราง Dialysis '{elementId}' ({mode}) มี {ids.Count} คอลัมน์ ต้องมี {expected} คอลัมน์พอดี (c0..c{expected - 1}) — แก้ชื่อหัวคอลัมน์ หน่วย หรือความกว้างได้ แต่ห้ามเพิ่ม/ลบคอลัมน์ เพราะข้อมูลผูกตามตำแหน่ง",
            });
        }

        for (var i = 0; i < ids.Count && i < expected; i++)
        {
            if (string.Equals(ids[i], "c" + i, StringComparison.OrdinalIgnoreCase))
                continue;
            issues.Add(new HprpLayoutIssue
            {
                Code = HprpLayoutIssueCodes.DialysisColumnKey,
                ElementId = elementId,
                Column = ids[i],
                Message = $"Dialysis table '{elementId}' ({mode}): column {i + 1} has key '{ids[i]}'; it must be 'c{i}' (cells are positional, do not reorder).",
                MessageTh = $"ตาราง Dialysis '{elementId}' ({mode}): คอลัมน์ที่ {i + 1} มี key '{ids[i]}' ต้องเป็น 'c{i}' — ห้ามสลับลำดับคอลัมน์ เพราะข้อมูลผูกตามตำแหน่ง",
            });
            break;
        }

        foreach (var b in element.Bindings ?? [])
        {
            var path = (b.Path ?? "").Trim();
            var marker = path.IndexOf(rows + "[].", StringComparison.OrdinalIgnoreCase);
            if (marker < 0 || string.IsNullOrWhiteSpace(b.Column))
                continue;
            var cell = path[(marker + rows.Length + 3)..];
            if (!cell.StartsWith('c') || !int.TryParse(cell[1..], out _))
                continue; // e.g. Note / other row fields: not positional
            if (string.Equals(cell, b.Column.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;
            issues.Add(new HprpLayoutIssue
            {
                Code = HprpLayoutIssueCodes.DialysisBindingPosition,
                ElementId = elementId,
                Column = b.Column.Trim(),
                Message = $"Dialysis table '{elementId}' ({mode}): binding '{path}' is placed on column '{b.Column.Trim()}'; it must stay on '{cell}'.",
                MessageTh = $"ตาราง Dialysis '{elementId}' ({mode}): ข้อมูล '{path}' ถูกวางในคอลัมน์ '{b.Column.Trim()}' ต้องอยู่ที่คอลัมน์ '{cell}' — ห้ามสลับตำแหน่งข้อมูล",
            });
        }
    }

    private static (string Rows, string Mode, int Columns)? DialysisSpec(HprpDesignerElement element)
    {
        foreach (var (suffix, mode, count) in DialysisTables)
        {
            var rows = element.BindRows?.Trim();
            if (rows is { Length: > 0 } && rows.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                && (rows.Length == suffix.Length || rows[rows.Length - suffix.Length - 1] == '.'))
                return (rows, mode, count);

            foreach (var b in element.Bindings ?? [])
            {
                var path = b.Path ?? "";
                var at = path.IndexOf(suffix + "[].", StringComparison.OrdinalIgnoreCase);
                if (at >= 0 && (at == 0 || path[at - 1] == '.'))
                    return (path[..(at + suffix.Length)], mode, count);
            }
        }

        return null;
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
