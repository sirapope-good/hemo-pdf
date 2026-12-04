using System.Collections.Concurrent;
using System.Text.Json;

namespace Hemo.Pdf.Application.Hprp.Studio;

/// <summary>
/// HEM-1074 Phase 6 (field picker): Thai descriptions for report-data fields, from
/// <c>{templatesRoot}/_shared/field-descriptions.th.json</c> (<c>{ "fields": { key: text } }</c>).
/// A key is a full path (<c>header.patient.hn</c>, array segments without <c>[]</c>) or a leaf name
/// (<c>hn</c>); the full path wins. Cached per file timestamp.
/// </summary>
public static class HprpFieldDescriptions
{
    public const string FileName = "field-descriptions.th.json";
    private const int ExampleMaxLength = 40;

    private static readonly ConcurrentDictionary<string, (DateTime Stamp, IReadOnlyDictionary<string, string> Map)> Cache = new();

    public static IReadOnlyDictionary<string, string> Load(string? templatesRoot)
    {
        if (string.IsNullOrWhiteSpace(templatesRoot))
            return Empty;
        var path = Path.Combine(templatesRoot, "_shared", FileName);
        if (!File.Exists(path))
            return Empty;
        var stamp = File.GetLastWriteTimeUtc(path);
        if (Cache.TryGetValue(path, out var hit) && hit.Stamp == stamp)
            return hit.Map;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (doc.RootElement.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in fields.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.Value.GetString()))
                        map[p.Name.Trim()] = p.Value.GetString()!.Trim();
                }
            }

            Cache[path] = (stamp, map);
            return map;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    public static string? Describe(IReadOnlyDictionary<string, string>? map, string path, string leaf)
    {
        if (map is null || map.Count == 0)
            return null;
        var normalized = path.Replace("[]", "", StringComparison.Ordinal);
        if (map.TryGetValue(normalized, out var full))
            return full;
        return map.TryGetValue(leaf, out var byLeaf) ? byLeaf : null;
    }

    /// <summary>Short display of a sample value; images / base64 are not echoed.</summary>
    public static string? Example(JsonElement value, string leaf)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                var s = value.GetString() ?? "";
                if (leaf.Contains("base64", StringComparison.OrdinalIgnoreCase) || s.StartsWith("data:", StringComparison.Ordinal))
                    return "(รูปภาพ)";
                s = s.ReplaceLineEndings(" ").Trim();
                return s.Length <= ExampleMaxLength ? s : s[..(ExampleMaxLength - 1)] + "…";
            case JsonValueKind.Number:
                return value.GetRawText();
            case JsonValueKind.True:
                return "true";
            case JsonValueKind.False:
                return "false";
            default:
                return null;
        }
    }

    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();
}
