using System.Text.Json;
using Hemo.Pdf.Core.Hprp.Table;

namespace Hemo.Pdf.Core.Hprp;

/// <summary>
/// Freedom-row <c>config-table</c>s show a fixed number of slots (preset <c>freedomRowCount</c>).
/// When the bound array (e.g. <c>sessions[]</c>) has more items than slots, the element is
/// repeated with <c>chrome.rowFrom</c>/<c>rowCount</c> windows so the flow puts each window on its
/// own page (same header/footer bands). Without this only the first slots were ever printed
/// (clinical-05 SOAP: 2 sessions per month, the rest silently dropped).
/// </summary>
public static class HprpDesignerFreedomPaging
{
    public static IReadOnlyList<HprpDesignerElement> Expand(
        IReadOnlyList<HprpDesignerElement> elements,
        IReadOnlyDictionary<string, HprpTablePreset>? presets,
        JsonElement? data)
    {
        if (elements.Count == 0 || data is not JsonElement root || root.ValueKind != JsonValueKind.Object)
            return elements;

        List<HprpDesignerElement>? result = null;
        for (var i = 0; i < elements.Count; i++)
        {
            var e = elements[i];
            var windows = Windows(e, presets, root);
            if (windows is null)
            {
                result?.Add(e);
                continue;
            }

            result ??= elements.Take(i).ToList();
            result.AddRange(windows);
        }

        return result ?? elements;
    }

    /// <summary>Windows for one element, or null when it does not need paging.</summary>
    public static IReadOnlyList<HprpDesignerElement>? Windows(
        HprpDesignerElement element,
        IReadOnlyDictionary<string, HprpTablePreset>? presets,
        JsonElement root)
    {
        if (!string.Equals(element.Type, HprpDesignerElementTypes.ConfigTable, StringComparison.OrdinalIgnoreCase))
            return null;
        if (element.Chrome?.RowFrom is not null)
            return null; // already windowed

        var preset = ResolvePreset(element, presets);
        if (preset is null
            || !string.Equals(preset.RowMode?.Trim(), HprpTableRowModes.Freedom, StringComparison.OrdinalIgnoreCase)
            || preset.StaticRows is { Count: > 0 })
        {
            return null;
        }

        var slots = Math.Max(1, preset.FreedomRowCount);
        var items = 0;
        foreach (var b in element.Bindings)
        {
            if (!string.Equals(b.Context, HprpTableBindingContexts.FreedomRow, StringComparison.OrdinalIgnoreCase))
                continue;
            items = Math.Max(items, CountArray(root, b.Path));
        }

        if (items <= slots)
            return null;

        var pages = (items + slots - 1) / slots;
        var list = new List<HprpDesignerElement>(pages);
        for (var p = 0; p < pages; p++)
        {
            var chrome = HprpChrome.Merge(element.Chrome, new HprpChrome { RowFrom = p * slots, RowCount = slots });
            list.Add(element.WithChrome(chrome!));
        }

        return list;
    }

    /// <summary>Length of the first <c>name[]</c> array in a binding path such as <c>sessions[].dateLabel</c>.</summary>
    public static int CountArray(JsonElement root, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return 0;

        var p = path.Trim();
        if (p.StartsWith("$.", StringComparison.Ordinal))
            p = p[2..];
        var cut = p.IndexOf("[]", StringComparison.Ordinal);
        if (cut <= 0)
            return 0;

        var current = root;
        foreach (var name in p[..cut].Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current.ValueKind != JsonValueKind.Object || !TryGet(current, name, out current))
                return 0;
        }

        return current.ValueKind == JsonValueKind.Array ? current.GetArrayLength() : 0;
    }

    private static bool TryGet(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
            return true;
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static HprpTablePreset? ResolvePreset(
        HprpDesignerElement element,
        IReadOnlyDictionary<string, HprpTablePreset>? presets)
    {
        if (element.TablePreset is not null
            && (!string.IsNullOrWhiteSpace(element.TablePreset.Id)
                || element.TablePreset.Columns is { Count: > 0 }))
        {
            return element.TablePreset;
        }

        if (!string.IsNullOrWhiteSpace(element.PresetId)
            && presets is not null
            && presets.TryGetValue(element.PresetId, out var loaded))
        {
            return loaded;
        }

        return element.TablePreset;
    }
}