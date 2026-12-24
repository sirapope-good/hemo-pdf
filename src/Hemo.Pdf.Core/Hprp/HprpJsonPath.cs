using System.Globalization;
using System.Text.Json;

namespace Hemo.Pdf.Core.Hprp;

/// <summary>
/// The one bind-path resolver for report data (review fix 4: was two classes — this one and
/// <c>Hprp.Table.HprpJsonPath</c> — with different rules).
/// <list type="bullet">
/// <item><c>$</c>, <c>$.a.b</c>, and the same without the prefix (<c>a.b</c>, <c>.a.b</c>); other <c>$</c>-tokens
/// such as <c>$branding.*</c> are not data paths and resolve to nothing.</item>
/// <item>Property names: exact match first, then case-insensitive.</item>
/// <item>Indexes: <c>a[0]</c>, <c>a[0][1]</c>, the <c>.length</c> pseudo-property of an array, and the table wildcard
/// <c>a[]</c> / <c>a[*]</c>, which takes its index from a <see cref="HprpJsonPathSlots"/> (slot for <c>*entries*</c>
/// arrays, else the freedom row, else the group); without slots a wildcard resolves to nothing.</item>
/// <item>Lookup by name (qe11): <c>assessments.pre[name=pale].checked</c>, aliases <c>[name=a|b]</c>; dots inside
/// <c>[...]</c> are part of the key.</item>
/// <item>Text: strings as-is, numbers as written in the JSON, booleans <c>Yes</c> / <c>No</c>, null = no value.</item>
/// </list>
/// </summary>
public static class HprpJsonPath
{
    public static JsonElement? Select(JsonElement? root, string? path) => Select(root, path, null);

    public static JsonElement? Select(JsonElement? root, string? path, HprpJsonPathSlots? slots)
    {
        if (root is null || string.IsNullOrWhiteSpace(path))
            return null;

        var trimmed = path.Trim();
        if (trimmed == "$")
            return root;

        string rest;
        if (trimmed.StartsWith("$.", StringComparison.Ordinal))
            rest = trimmed[2..];
        else if (trimmed.StartsWith("$[", StringComparison.Ordinal))
            rest = trimmed[1..];
        else if (trimmed.StartsWith('$'))
            return null;
        else
            rest = trimmed.TrimStart('.');

        if (rest.Length == 0)
            return null;

        var current = root.Value;
        foreach (var token in SplitTokens(rest))
        {
            if (!TryStep(ref current, token, slots))
                return null;
        }

        return current;
    }

    /// <summary>Display text of a selected value (see the class summary for the rules).</summary>
    public static string? AsString(JsonElement? element)
    {
        if (element is null)
            return null;

        var value = element.Value;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "Yes",
            JsonValueKind.False => "No",
            JsonValueKind.Null => null,
            JsonValueKind.Undefined => null,
            _ => value.GetRawText(),
        };
    }

    /// <summary>Text at <paramref name="path"/> (config-table cells; wildcards use the slots).</summary>
    public static string? ReadAt(
        JsonElement root,
        string path,
        int groupIndex = -1,
        int slotIndex = -1,
        int freedomRowIndex = -1)
    {
        if (string.IsNullOrWhiteSpace(path) || root.ValueKind != JsonValueKind.Object)
            return null;
        return AsString(Select(root, path, new HprpJsonPathSlots(groupIndex, slotIndex, freedomRowIndex)));
    }

    /// <summary>True for JSON <c>true</c> or the string <c>"true"</c> (any case) at <paramref name="path"/>.</summary>
    public static bool ReadBoolAt(JsonElement root, string path, int groupIndex, int slotIndex)
    {
        if (string.IsNullOrWhiteSpace(path) || root.ValueKind != JsonValueKind.Object)
            return false;
        var selected = Select(root, path, new HprpJsonPathSlots(groupIndex, slotIndex, -1));
        if (selected is not { } value)
            return false;
        return value.ValueKind == JsonValueKind.True
            || (value.ValueKind == JsonValueKind.String
                && string.Equals(value.GetString()?.Trim(), "true", StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsTruthy(JsonElement? element)
    {
        if (element is null)
            return false;

        var value = element.Value;
        return value.ValueKind switch
        {
            JsonValueKind.Undefined or JsonValueKind.Null => false,
            JsonValueKind.False => false,
            JsonValueKind.String => !string.IsNullOrWhiteSpace(value.GetString()),
            JsonValueKind.Number => value.TryGetDecimal(out var n) && n != 0,
            JsonValueKind.Array => value.GetArrayLength() > 0,
            JsonValueKind.Object => true,
            JsonValueKind.True => true,
            _ => true,
        };
    }

    /// <summary>
    /// qe11: lookup-by-name for arrays of named items, e.g. <c>assessments.pre[name=pale].checked</c> or
    /// <c>[name=dyspnea|dys]</c> (keys tried in order). The item's <c>name</c> matches a key exactly or as a
    /// <c>:key</c> / <c>.key</c> suffix, case-insensitive (same rule as the ThaiUR C# form). No match = no value.
    /// </summary>
    private const string NameLookupPrefix = "name=";

    /// <summary>Split on '.' outside <c>[...]</c> (a lookup key may contain dots, e.g. <c>complication.hypo</c>).</summary>
    private static List<string> SplitTokens(string rest)
    {
        var tokens = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < rest.Length; i++)
        {
            var ch = rest[i];
            if (ch == '[') depth++;
            else if (ch == ']' && depth > 0) depth--;
            else if (ch == '.' && depth == 0)
            {
                tokens.Add(rest[start..i]);
                start = i + 1;
            }
        }

        tokens.Add(rest[start..]);
        return tokens
            .Select(t => t.Trim())
            .Where(t => t.Length > 0)
            .ToList();
    }

    private static bool TryNameLookup(JsonElement array, string raw, out JsonElement found)
    {
        found = default;
        var keys = raw[NameLookupPrefix.Length..]
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var key in keys)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                if (!item.TryGetProperty("name", out var nameEl)
                    && !TryGetPropertyIgnoreCase(item, "name", out nameEl))
                    continue;
                if (nameEl.ValueKind != JsonValueKind.String)
                    continue;
                if (NameMatches(nameEl.GetString(), key))
                {
                    found = item;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool NameMatches(string? name, string key)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(key))
            return false;
        return string.Equals(name, key, StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(":" + key, StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("." + key, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryStep(ref JsonElement current, string token, HprpJsonPathSlots? slots)
    {
        var name = token;
        var bracket = token.IndexOf('[', StringComparison.Ordinal);
        var indexes = new List<string>();
        if (bracket >= 0)
        {
            name = token[..bracket];
            var rest = token[bracket..];
            while (rest.Length > 0)
            {
                if (rest[0] != '[')
                    return false;
                var close = rest.IndexOf(']', StringComparison.Ordinal);
                if (close < 0)
                    return false;
                indexes.Add(rest[1..close].Trim());
                rest = rest[(close + 1)..];
            }
        }

        if (name.Length > 0)
        {
            if (indexes.Count == 0
                && string.Equals(name, "length", StringComparison.OrdinalIgnoreCase)
                && current.ValueKind == JsonValueKind.Array)
            {
                current = JsonSerializer.SerializeToElement(current.GetArrayLength());
                return true;
            }

            if (current.ValueKind != JsonValueKind.Object)
                return false;

            if (!current.TryGetProperty(name, out var next)
                && !TryGetPropertyIgnoreCase(current, name, out next))
            {
                return false;
            }

            current = next;
        }

        foreach (var raw in indexes)
        {
            if (current.ValueKind != JsonValueKind.Array)
                return false;

            if (raw.StartsWith(NameLookupPrefix, StringComparison.OrdinalIgnoreCase))
            {
                if (!TryNameLookup(current, raw, out var match))
                    return false;
                current = match;
                continue;
            }

            int at;
            if (raw.Length == 0 || raw == "*")
            {
                if (slots is null)
                    return false;
                at = slots.Value.IndexFor(name);
            }
            else if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out at))
            {
                return false;
            }

            if (at < 0 || at >= current.GetArrayLength())
                return false;

            current = current[at];
        }

        return true;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var property in obj.EnumerateObject())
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

/// <summary>
/// Row context for wildcard indexes (<c>months[].entries[].hct</c>): an array whose name contains
/// <c>entries</c> takes <see cref="Slot"/>; any other array takes <see cref="FreedomRow"/> when set, else <see cref="Group"/>.
/// </summary>
public readonly record struct HprpJsonPathSlots(int Group, int Slot, int FreedomRow)
{
    public int IndexFor(string arrayName) =>
        arrayName.Contains("entries", StringComparison.OrdinalIgnoreCase)
            ? Slot
            : FreedomRow >= 0 ? FreedomRow : Group;
}
