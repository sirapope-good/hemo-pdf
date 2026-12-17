using System.Text.Json;

namespace Hemo.Pdf.Core.Hprp.Library;

/// <summary>Result of checking one bind path against a field schema.</summary>
public enum HprpSchemaBindStatus
{
    /// <summary>Path is a field of the schema (or under an open-key object).</summary>
    Ok,

    /// <summary>Path (or a segment of it) is not in the schema: a typo or a field the data source does not serve.</summary>
    Unknown,

    /// <summary>Lookup-by-name key (<c>[name=...]</c>) is not one of the array's known item names.</summary>
    UnknownKey,

    /// <summary>Not a data path (<c>$branding.*</c>, blank) — not checked.</summary>
    NotChecked,
}

public readonly record struct HprpSchemaBindResult(HprpSchemaBindStatus Status, string? Message = null, string? Origin = null)
{
    public bool IsProblem => Status is HprpSchemaBindStatus.Unknown or HprpSchemaBindStatus.UnknownKey;
}

/// <summary>
/// HEM-1074 live schema: index of a field schema (<c>fields[].path / kind / children</c> as served by
/// <c>/api/hprp/adapters/{id}/schema</c>) that bind paths are validated against. Same path rules as
/// <see cref="HprpJsonPath"/>: optional <c>$.</c>, case-insensitive names, <c>[n]</c> / <c>[]</c> / <c>[*]</c> indexes,
/// <c>.length</c> of an array, lookup by name <c>[name=a|b]</c> (key checked against the array's <c>dynamicKeys</c>
/// when the schema marks them complete), and any key under an <c>openKeys</c> (dictionary) object.
/// </summary>
public sealed class HprpSchemaCatalog
{
    private readonly Dictionary<string, Node> _nodes = new(StringComparer.OrdinalIgnoreCase);

    private HprpSchemaCatalog(string source, bool authoritative)
    {
        Source = source;
        Authoritative = authoritative;
    }

    /// <summary><c>backend-live</c>, <c>local-model-fallback</c>, <c>sample</c> or <c>adapter-file</c>.</summary>
    public string Source { get; }

    /// <summary>True when the schema lists every field the data source serves (live BE schema or its local model fallback).</summary>
    public bool Authoritative { get; }

    public int Count => _nodes.Count;

    public static HprpSchemaCatalog FromSchema(JsonElement schema)
    {
        var isObject = schema.ValueKind == JsonValueKind.Object;
        var source = isObject && schema.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.String
            ? s.GetString() ?? "unknown"
            : isObject && schema.TryGetProperty("derivedFromSample", out var d) && d.ValueKind == JsonValueKind.True
                ? "sample"
                : "adapter-file";
        var authoritative = isObject
            && schema.TryGetProperty("authoritative", out var a)
            && a.ValueKind == JsonValueKind.True;
        var catalog = new HprpSchemaCatalog(source, authoritative);
        if (isObject && schema.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array)
        {
            foreach (var field in fields.EnumerateArray())
                catalog.Add(field);
            catalog.OpenEmptyComputedItems();
        }

        return catalog;
    }

    /// <summary>True when <paramref name="path"/> (schema notation, e.g. <c>dialysisRecords[].bps</c>) is a field.</summary>
    public bool Contains(string path) => _nodes.ContainsKey(Canon(path));

    public HprpSchemaBindResult Check(string? bind)
    {
        var normalized = HprpReferenceValidator.NormalizeBindPath(bind);
        if (normalized is null)
            return new HprpSchemaBindResult(HprpSchemaBindStatus.NotChecked);
        if (normalized == "$")
            return new HprpSchemaBindResult(HprpSchemaBindStatus.Ok);
        if (!normalized.StartsWith("$.", StringComparison.Ordinal))
            return new HprpSchemaBindResult(HprpSchemaBindStatus.NotChecked);

        var tokens = SplitTokens(normalized[2..]);
        var key = "";
        Node? node = null;
        for (var t = 0; t < tokens.Count; t++)
        {
            if (!TryParseToken(tokens[t], out var name, out var indexes))
                return Unknown($"'{bind}' is not a valid path (brackets).");

            if (name.Length > 0)
            {
                if (node is { IsArray: true } && indexes.Count == 0 && t == tokens.Count - 1
                    && string.Equals(name, "length", StringComparison.OrdinalIgnoreCase))
                    return new HprpSchemaBindResult(HprpSchemaBindStatus.Ok, null, node.Origin);
                if (node is { OpenKeys: true })
                    return new HprpSchemaBindResult(HprpSchemaBindStatus.Ok, null, node.Origin);

                key = key.Length == 0 ? name : key + "." + name;
                if (!_nodes.TryGetValue(key, out node))
                    return Unknown($"'{key}' is not a field of the {Source} schema");
            }

            foreach (var index in indexes)
            {
                if (node is not { IsArray: true })
                    return Unknown($"'{key}' is not an array (index [{index}])");

                if (index.StartsWith("name=", StringComparison.OrdinalIgnoreCase))
                {
                    var aliases = index["name=".Length..]
                        .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (aliases.Length == 0)
                        return Unknown($"'{bind}' has an empty [name=] lookup");
                    if (node.DynamicKeysComplete && node.DynamicKeys is { Count: > 0 } keys
                        && !aliases.Any(alias => keys.Any(k => NameMatches(k, alias))))
                    {
                        return new HprpSchemaBindResult(
                            HprpSchemaBindStatus.UnknownKey,
                            $"[{index}] is not an item of '{key}' (known: {string.Join(", ", keys.Take(12))}{(keys.Count > 12 ? ", ..." : "")})",
                            node.Origin);
                    }
                }
                else if (index.Length > 0 && index != "*" && !int.TryParse(index, out _))
                {
                    return Unknown($"'{bind}' has an invalid index [{index}]");
                }

                key += "[]";
                if (!_nodes.TryGetValue(key, out node))
                    return Unknown($"'{key}' has no item fields in the {Source} schema");
            }
        }

        return new HprpSchemaBindResult(HprpSchemaBindStatus.Ok, null, node?.Origin);
    }

    private static HprpSchemaBindResult Unknown(string message) => new(HprpSchemaBindStatus.Unknown, message);

    /// <summary>
    /// A computed array whose items the sample could not show (e.g. <c>defaultForm.dialysis.hdRows</c> when the
    /// sample record is HDF) has no item fields; its items are open instead of every column being "unknown".
    /// Backend arrays always carry their item fields, so they stay strict.
    /// </summary>
    private void OpenEmptyComputedItems()
    {
        var keys = _nodes.Keys.ToList();
        foreach (var key in keys)
        {
            if (!key.EndsWith("[]", StringComparison.Ordinal))
                continue;
            var item = _nodes[key];
            if (!string.Equals(item.Origin, "computed", StringComparison.OrdinalIgnoreCase))
                continue;
            var prefix = key + ".";
            if (!keys.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                item.OpenKeys = true;
        }
    }

    private void Add(JsonElement field)
    {
        if (field.ValueKind != JsonValueKind.Object)
            return;
        var path = Str(field, "path");
        if (string.IsNullOrWhiteSpace(path))
            return;
        var type = Str(field, "type") ?? "string";
        var kind = Str(field, "kind") ?? KindOf(type);
        var origin = Str(field, "origin");
        var isArray = string.Equals(kind, "array", StringComparison.OrdinalIgnoreCase)
            || string.Equals(type, "array", StringComparison.OrdinalIgnoreCase);
        var node = new Node
        {
            IsArray = isArray,
            Origin = origin,
            OpenKeys = field.TryGetProperty("openKeys", out var open) && open.ValueKind == JsonValueKind.True,
            DynamicKeysComplete = field.TryGetProperty("dynamicKeysComplete", out var complete) && complete.ValueKind == JsonValueKind.True,
        };
        if (field.TryGetProperty("dynamicKeys", out var dyn) && dyn.ValueKind == JsonValueKind.Array)
        {
            node.DynamicKeys = dyn.EnumerateArray()
                .Where(k => k.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(k.GetString()))
                .Select(k => k.GetString()!.Trim())
                .ToList();
        }

        var canon = Canon(path);
        if (_nodes.TryGetValue(canon, out var existing))
        {
            // Same path from two schemas (e.g. adapter + sample): keep the richer flags.
            existing.IsArray |= node.IsArray;
            existing.OpenKeys |= node.OpenKeys;
            existing.Origin ??= node.Origin;
            if (node.DynamicKeys is { Count: > 0 } && existing.DynamicKeys is not { Count: > 0 })
            {
                existing.DynamicKeys = node.DynamicKeys;
                existing.DynamicKeysComplete = node.DynamicKeysComplete;
            }
        }
        else
        {
            _nodes[canon] = node;
        }

        if (isArray && !_nodes.ContainsKey(canon + "[]"))
            _nodes[canon + "[]"] = new Node { Origin = origin };

        if (field.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in children.EnumerateArray())
                Add(child);
        }
    }

    private static string KindOf(string type) => type.ToLowerInvariant() switch
    {
        "array" => "array",
        "object" => "object",
        "boolean" => "boolean",
        "date" => "date",
        _ => "scalar",
    };

    private static string? Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Schema-notation key: no <c>$.</c>, every index written <c>[]</c>.</summary>
    internal static string Canon(string path)
    {
        var p = path.Trim();
        if (p.StartsWith("$.", StringComparison.Ordinal))
            p = p[2..];
        p = p.TrimStart('.');
        var tokens = SplitTokens(p);
        var parts = new List<string>(tokens.Count);
        foreach (var token in tokens)
        {
            if (!TryParseToken(token, out var name, out var indexes))
                return p;
            parts.Add(name + string.Concat(indexes.Select(_ => "[]")));
        }

        return string.Join(".", parts);
    }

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
        return tokens.Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
    }

    private static bool TryParseToken(string token, out string name, out List<string> indexes)
    {
        indexes = [];
        var bracket = token.IndexOf('[', StringComparison.Ordinal);
        if (bracket < 0)
        {
            name = token;
            return true;
        }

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

        return true;
    }

    /// <summary>Same rule as <see cref="HprpJsonPath"/> lookup by name: exact, or a <c>:key</c> / <c>.key</c> suffix.</summary>
    private static bool NameMatches(string name, string key) =>
        string.Equals(name, key, StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(":" + key, StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("." + key, StringComparison.OrdinalIgnoreCase);

    private sealed class Node
    {
        public bool IsArray { get; set; }
        public bool OpenKeys { get; set; }
        public string? Origin { get; set; }
        public List<string>? DynamicKeys { get; set; }
        public bool DynamicKeysComplete { get; set; }
    }
}
