using System.Text.Json;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Hprp.Table;

namespace Hemo.Pdf.Core.Hprp.Library;

/// <summary>What the reference checks may look up. Every member is optional; a missing lookup skips that rule.</summary>
public sealed class HprpReferenceContext
{
    /// <summary>True when the shared library (or file seeds) has the item. Null skips the existence rule.</summary>
    public Func<string, string, bool>? LibraryHas { get; init; }

    /// <summary>Sample / report data the bind paths are checked against. Null skips the bind rule.</summary>
    public JsonElement? Sample { get; init; }

    /// <summary>Maps legacy header ids (e.g. <c>thaiur-header-v1</c>) to the library id.</summary>
    public Func<string, string>? CanonicalHeaderId { get; init; }
}

public sealed class HprpReferenceReport
{
    /// <summary>Problems that make the template render wrongly (missing preset, dense widget the designer cannot host).</summary>
    public List<string> Errors { get; } = [];

    /// <summary>Advisory: bind paths not found in the sample, ignored layout sections.</summary>
    public List<string> Warnings { get; } = [];

    public IReadOnlyList<HprpLibraryReference> References { get; init; } = [];

    /// <summary>(kind, id) referenced but neither embedded nor in the library.</summary>
    public List<(string Kind, string Id)> MissingLibraryItems { get; } = [];

    public int CheckedBinds { get; set; }

    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// Reference-level checks on top of the structural <see cref="HprpValidator"/> (HEM-1074 Phase 4):
/// referenced presets exist (embedded or library), dense widgets are ones the designer host renders,
/// layout sections match the layout mode, and bind paths resolve in the sample data.
/// Structural validation stays the gate for reading packages, so existing .hprp files keep loading.
/// </summary>
public static class HprpReferenceValidator
{
    /// <summary>Dense widget ids <c>AbsoluteDenseWidgetHost</c> can draw inside a designer layout.</summary>
    public static readonly IReadOnlySet<string> DesignerDenseWidgets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        HprpWidgetIds.ThaiUrHeader,
        HprpWidgetIds.ClinicalHctEpoAnnualTable,
        HprpWidgetIds.ClinicalHctEpoCopay,
        HprpWidgetIds.ClinicalSoapTable,
        HprpWidgetIds.ClinicalChecklistPatient,
        HprpWidgetIds.ClinicalChecklistGrid,
        HprpWidgetIds.ClinicalChecklistTextNotes,
        HprpWidgetIds.ClinicalConsentNarrative,
        HprpWidgetIds.ClinicalPrescriptionColumns,
    };

    public static HprpReferenceReport Validate(HprpPackage package, HprpReferenceContext? context = null)
    {
        context ??= new HprpReferenceContext();
        var references = HprpLibraryReferences.Collect(package.Layout, context.CanonicalHeaderId);
        var report = new HprpReferenceReport { References = references };
        var designer = HprpLayoutModes.IsDesigner(package.Manifest);

        CheckModeSections(package, designer, report);
        if (designer)
            CheckDenseWidgets(package.Layout.Elements, "layout.elements", report, IsHemosheetFormPackage(package));
        CheckLibrary(package, references, context, report);
        if (designer && context.Sample is { } sample && sample.ValueKind == JsonValueKind.Object)
            CheckBinds(package.Layout.Elements, "layout.elements", sample, report);

        return report;
    }

    private static void CheckModeSections(HprpPackage package, bool designer, HprpReferenceReport report)
    {
        var layout = package.Layout;
        if (designer)
        {
            if (layout.Body.Count > 0)
                report.Warnings.Add("layout.body is ignored when layoutMode is designer.");
            if (layout.Sections.Count > 0)
                report.Warnings.Add("layout.sections is ignored when layoutMode is designer.");
            if (layout.Widgets.Count > 0)
                report.Warnings.Add("layout.widgets is ignored when layoutMode is designer.");
            return;
        }

        if (layout.Elements.Count > 0)
            report.Warnings.Add("layout.elements is ignored unless layoutMode is designer.");
    }

    /// <summary>
    /// Phase 5: clinical-03 designer variants (layoutKind DefaultForm / ThaiUrForm) print the C#
    /// hemosheet sections as dense widgets (<c>hemosheet-default.*</c>, <c>hemosheet-thaiur.*</c>).
    /// The Rama variant (layoutKind UniquePlanner on clinical-03) uses <c>hemosheet-rama.*</c>.
    /// </summary>
    private static bool IsHemosheetFormPackage(HprpPackage package)
    {
        var kind = package.Manifest.LayoutKind?.Trim();
        return string.Equals(kind, "DefaultForm", StringComparison.OrdinalIgnoreCase)
            || string.Equals(kind, "ThaiUrForm", StringComparison.OrdinalIgnoreCase)
            || (string.Equals(kind, "UniquePlanner", StringComparison.OrdinalIgnoreCase)
                && ClinicalReportCatalog.IsHemodialysisRecord(package.Manifest.Id));
    }

    private static void CheckDenseWidgets(
        IReadOnlyList<HprpDesignerElement> elements,
        string path,
        HprpReferenceReport report,
        bool hemosheetForm = false)
    {
        for (var i = 0; i < elements.Count; i++)
        {
            var el = elements[i];
            var p = $"{path}[{i}]";
            if (string.Equals(el.Type?.Trim(), HprpDesignerElementTypes.Dense, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(el.Widget)
                && !DesignerDenseWidgets.Contains(el.Widget.Trim())
                && !(hemosheetForm && HprpWidgetIds.IsHemosheetFormWidget(el.Widget)))
            {
                report.Errors.Add($"{p}.widget '{el.Widget}' is not supported in designer layouts (prints \"Unknown dense widget\").");
            }

            if (el.Children is { Count: > 0 } kids)
                CheckDenseWidgets(kids, p + ".children", report, hemosheetForm);
        }
    }

    private static void CheckLibrary(
        HprpPackage package,
        IReadOnlyList<HprpLibraryReference> references,
        HprpReferenceContext context,
        HprpReferenceReport report)
    {
        var embedded = new HashSet<string>(
            package.EmbeddedLibrary.Select(i => i.Kind + "/" + i.Id),
            StringComparer.OrdinalIgnoreCase);

        foreach (var reference in references)
        {
            // Fragments are copied into the layout; their libraryRef is provenance only.
            if (reference.Kind == HprpLibraryKinds.Fragments)
                continue;

            if (embedded.Contains(reference.Kind + "/" + reference.Id))
                continue;
            if (context.LibraryHas is null || context.LibraryHas(reference.Kind, reference.Id))
                continue;

            var noun = reference.Kind == HprpLibraryKinds.Tables ? "table preset" : "header preset";
            report.Errors.Add($"{reference.ElementPath}: {noun} '{reference.Id}' is not in the library and not embedded.");
            if (!report.MissingLibraryItems.Any(m => m.Kind == reference.Kind
                    && string.Equals(m.Id, reference.Id, StringComparison.OrdinalIgnoreCase)))
                report.MissingLibraryItems.Add((reference.Kind, reference.Id));
        }
    }

    private static void CheckBinds(
        IReadOnlyList<HprpDesignerElement> elements,
        string path,
        JsonElement sample,
        HprpReferenceReport report)
    {
        for (var i = 0; i < elements.Count; i++)
        {
            var el = elements[i];
            var p = $"{path}[{i}]";
            Check(el.Bind, p + ".bind");
            Check(el.BindRows, p + ".bindRows");
            Check(el.ColumnHeadersBind, p + ".columnHeadersBind");
            Check(el.BindParagraphs, p + ".bindParagraphs");
            if (el.Items is { } items)
            {
                for (var k = 0; k < items.Count; k++)
                {
                    Check(items[k].Bind, $"{p}.items[{k}].bind");
                    Check(items[k].Bind2, $"{p}.items[{k}].bind2");
                }
            }

            if (el.Segments is { } segments)
            {
                for (var k = 0; k < segments.Count; k++)
                    Check(segments[k].Bind, $"{p}.segments[{k}].bind");
            }

            if (el.Children is { Count: > 0 } kids)
                CheckBinds(kids, p + ".children", sample, report);
        }

        void Check(string? bind, string where)
        {
            if (string.IsNullOrWhiteSpace(bind))
                return;
            var result = Resolves(sample, bind);
            if (result is null)
                return;
            report.CheckedBinds++;
            if (result == false)
                report.Warnings.Add($"{where} '{bind}' is not in the sample data.");
        }
    }

    /// <summary>
    /// True/false when the path can be checked against <paramref name="root"/>; null when it cannot be decided
    /// (not a <c>$.</c> path, or an empty array on the way). Supports <c>$.a.b</c>, <c>$.a[0].b</c>, <c>$.a[].b</c>
    /// and the <c>.length</c> pseudo-property.
    /// </summary>
    public static bool? Resolves(JsonElement root, string bind)
    {
        var path = NormalizeBindPath(bind);
        if (path is null)
            return null;
        if (path == "$")
            return true;
        if (!path.StartsWith("$.", StringComparison.Ordinal))
            return null;

        var current = root;
        foreach (var raw in path[2..].Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var token = raw;
            var name = token;
            var indexes = new List<string>();
            var bracket = token.IndexOf('[');
            if (bracket >= 0)
            {
                name = token[..bracket];
                var rest = token[bracket..];
                while (rest.StartsWith('['))
                {
                    var close = rest.IndexOf(']');
                    if (close < 0)
                        return null;
                    indexes.Add(rest[1..close]);
                    rest = rest[(close + 1)..];
                }
            }

            if (name.Length > 0)
            {
                if (name == "length" && current.ValueKind == JsonValueKind.Array && indexes.Count == 0)
                    return true;
                if (current.ValueKind != JsonValueKind.Object)
                    return current.ValueKind == JsonValueKind.Null ? null : false;
                if (!TryGetPropertyIgnoreCase(current, name, out var next))
                    return false;
                current = next;
            }

            foreach (var index in indexes)
            {
                if (current.ValueKind != JsonValueKind.Array)
                    return current.ValueKind == JsonValueKind.Null ? null : false;
                var length = current.GetArrayLength();
                if (length == 0)
                    return null;
                var at = index.Length == 0 || index == "*" ? 0 : int.TryParse(index, out var n) ? n : -1;
                if (at < 0)
                    return null;
                if (at >= length)
                    return null;
                current = current[at];
            }
        }

        return true;
    }

    /// <summary>
    /// Same normalisation the renderers apply: <c>demographics.gender</c> and <c>.demographics.gender</c> mean
    /// <c>$.demographics.gender</c>. Branding tokens (<c>$branding.*</c>) and other <c>$</c>-forms are not data binds
    /// and return null (not checked).
    /// </summary>
    public static string? NormalizeBindPath(string? bind)
    {
        if (string.IsNullOrWhiteSpace(bind))
            return null;
        var path = bind.Trim();
        if (path == "$" || path.StartsWith("$.", StringComparison.Ordinal) || path.StartsWith("$[", StringComparison.Ordinal))
            return path;
        if (path.StartsWith('$'))
            return null;
        path = path.TrimStart('.');
        return path.Length == 0 ? null : "$." + path;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value))
            return true;
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
