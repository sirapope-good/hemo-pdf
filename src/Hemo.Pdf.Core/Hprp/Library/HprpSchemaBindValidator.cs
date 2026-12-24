using Hemo.Pdf.Core.Hprp.Header;
using Hemo.Pdf.Core.Hprp.Table;

namespace Hemo.Pdf.Core.Hprp.Library;

/// <summary>One bind that the schema does not know.</summary>
public sealed record HprpSchemaBindIssue(string Where, string Bind, HprpSchemaBindStatus Status, string Message)
{
    /// <summary>Thai text for Studio (problem list next to Save / Publish).</summary>
    public string MessageTh => Status == HprpSchemaBindStatus.UnknownKey
        ? $"{Where}: '{Bind}' — ชื่อรายการใน [name=...] ไม่มีในระบบ ({Message})"
        : $"{Where}: '{Bind}' — ไม่มี field นี้ในข้อมูลของระบบ ({Message})";
}

public sealed class HprpSchemaBindReport
{
    public string Source { get; init; } = "";
    public bool Authoritative { get; init; }
    public int Checked { get; set; }
    public List<HprpSchemaBindIssue> Issues { get; } = [];
    public bool HasProblems => Issues.Count > 0;
}

/// <summary>
/// HEM-1074 strict bind validation: every data path a designer layout reads (element bind / bindRows /
/// columnHeadersBind / bindParagraphs / omitWhenEmpty / chrome.rowsFromBind, box-text items, field-row segments,
/// config-table bindings[].path, inline header preset lines, group children) is checked against a
/// <see cref="HprpSchemaCatalog"/>. Paths that are not data paths (<c>$branding.*</c>) are skipped.
/// </summary>
public static class HprpSchemaBindValidator
{
    public static HprpSchemaBindReport Validate(HprpLayout layout, HprpSchemaCatalog catalog)
    {
        var report = new HprpSchemaBindReport { Source = catalog.Source, Authoritative = catalog.Authoritative };
        foreach (var (where, bind) in CollectBinds(layout.Elements))
        {
            if (IsIntentionalBlank(bind))
                continue;
            var result = catalog.Check(bind);
            if (result.Status == HprpSchemaBindStatus.NotChecked)
                continue;
            report.Checked++;
            if (result.IsProblem)
                report.Issues.Add(new HprpSchemaBindIssue(where, bind.Trim(), result.Status, result.Message ?? ""));
        }

        return report;
    }

    /// <summary>Designer spacers that bind to nothing on purpose (<c>defaultForm.blank</c>, <c>thaiur.__blank</c>).</summary>
    public static bool IsIntentionalBlank(string bind)
    {
        var b = bind.Trim();
        if (b.StartsWith("$.", StringComparison.Ordinal))
            b = b[2..];
        return b.Equals("defaultForm.blank", StringComparison.OrdinalIgnoreCase)
            || b.EndsWith("__blank", StringComparison.OrdinalIgnoreCase);
    }

    public static IEnumerable<(string Where, string Bind)> CollectBinds(
        IReadOnlyList<HprpDesignerElement>? elements,
        string path = "layout.elements")
    {
        if (elements is null)
            yield break;
        for (var i = 0; i < elements.Count; i++)
        {
            var el = elements[i];
            var id = string.IsNullOrWhiteSpace(el.Id) ? $"{path}[{i}]" : el.Id;
            foreach (var (where, bind) in Own(el, id))
            {
                if (!string.IsNullOrWhiteSpace(bind))
                    yield return (where, bind);
            }

            if (el.Children is { Count: > 0 } kids)
            {
                foreach (var child in CollectBinds(kids, $"{path}[{i}].children"))
                    yield return child;
            }
        }
    }

    private static IEnumerable<(string Where, string? Bind)> Own(HprpDesignerElement el, string id)
    {
        yield return (id + ".bind", el.Bind);
        yield return (id + ".bindRows", el.BindRows);
        yield return (id + ".columnHeadersBind", el.ColumnHeadersBind);
        yield return (id + ".bindParagraphs", el.BindParagraphs);
        yield return (id + ".omitWhenEmpty", el.OmitWhenEmpty);
        yield return (id + ".chrome.rowsFromBind", el.Chrome?.RowsFromBind);
        if (el.Items is { } items)
        {
            for (var k = 0; k < items.Count; k++)
            {
                yield return ($"{id}.items[{k}].bind", items[k].Bind);
                yield return ($"{id}.items[{k}].bind2", items[k].Bind2);
            }
        }

        if (el.Segments is { } segments)
        {
            for (var k = 0; k < segments.Count; k++)
                yield return ($"{id}.segments[{k}].bind", segments[k].Bind);
        }

        var bindings = el.Bindings ?? [];
        for (var k = 0; k < bindings.Count; k++)
            yield return ($"{id}.bindings[{k}] ({bindings[k].Column})", bindings[k].Path);

        if (el.HeaderPreset is { } preset)
        {
            foreach (var (where, bind) in HprpHeaderLayoutEngine.BoundPaths(preset, el.BottomMode))
                yield return ($"{id}.header {where}", bind);
        }
    }
}
