using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hemo.Pdf.Core.Hprp;

namespace Hemo.Pdf.Application.Hprp.Store;

/// <summary>Revision content format: the Studio DTO shape <c>{manifest, layout, labels}</c>.</summary>
public static class HprpPackageJson
{
    private static readonly JsonSerializerOptions Options = new(HprpJson.Options)
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize(HprpPackage package) =>
        JsonSerializer.Serialize(HprpStudioPackageDto.FromPackage(package), Options);

    /// <summary>
    /// Content with an optional <c>sample</c> payload (Phase 3: DB-only templates have no <c>sample.json</c> on disk).
    /// Readers that only know <c>{manifest, layout, labels}</c> ignore the extra property.
    /// </summary>
    public static string Serialize(HprpPackage package, JsonElement? sample)
    {
        if (sample is not { } value || value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return Serialize(package);

        var node = JsonSerializer.SerializeToNode(HprpStudioPackageDto.FromPackage(package), Options)!.AsObject();
        node["sample"] = JsonNode.Parse(value.GetRawText());
        return node.ToJsonString(Options);
    }

    /// <summary>The <c>sample</c> payload stored with a revision, if any.</summary>
    public static JsonElement? ReadSample(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(content);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("sample", out var sample)
                && sample.ValueKind == JsonValueKind.Object)
                return sample.Clone();
        }
        catch (JsonException)
        {
        }

        return null;
    }

    public static HprpPackage Deserialize(string json, string sourcePath)
    {
        var dto = JsonSerializer.Deserialize<HprpStudioPackageDto>(json, Options)
            ?? throw new InvalidOperationException("Empty HPRP revision content.");
        return dto.ToPackage(sourcePath);
    }

    public static JsonNode? ToNode(HprpPackage? package) =>
        package is null ? null : JsonSerializer.SerializeToNode(HprpStudioPackageDto.FromPackage(package), Options);
}

/// <summary>Short, human-readable diff for the edit log (what changed, not the full content).</summary>
public static class HprpChangeSummary
{
    private const int MaxNames = 6;

    public static string Describe(HprpPackage? before, HprpPackage after, string? baseline = null)
    {
        var a = HprpPackageJson.ToNode(before)?.AsObject();
        var b = HprpPackageJson.ToNode(after)!.AsObject();
        if (a is null)
            return "created" + (string.IsNullOrWhiteSpace(baseline) ? "" : " (no " + baseline + ")");

        var parts = new List<string>();
        var manifest = ChangedKeys(a["manifest"] as JsonObject, b["manifest"] as JsonObject);
        if (manifest.Count > 0)
            parts.Add("manifest: " + Names(manifest));

        var layoutA = a["layout"] as JsonObject;
        var layoutB = b["layout"] as JsonObject;
        var layoutKeys = ChangedKeys(layoutA, layoutB, ignore: "elements");
        if (layoutKeys.Count > 0)
            parts.Add("layout: " + Names(layoutKeys));

        var elements = DiffById(layoutA?["elements"] as JsonArray, layoutB?["elements"] as JsonArray);
        if (elements is not null)
            parts.Add("elements: " + elements);

        var labelsA = a["labels"] as JsonObject ?? new JsonObject();
        var labelsB = b["labels"] as JsonObject ?? new JsonObject();
        foreach (var language in labelsA.Select(p => p.Key).Union(labelsB.Select(p => p.Key)).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var la = labelsA[language] as JsonObject;
            var lb = labelsB[language] as JsonObject;
            if (la is null)
            {
                parts.Add($"labels.{language}: added language");
                continue;
            }

            if (lb is null)
            {
                parts.Add($"labels.{language}: removed language");
                continue;
            }

            var added = lb.Select(p => p.Key).Except(la.Select(p => p.Key)).ToList();
            var removed = la.Select(p => p.Key).Except(lb.Select(p => p.Key)).ToList();
            var changed = la.Select(p => p.Key).Intersect(lb.Select(p => p.Key))
                .Where(k => !JsonNode.DeepEquals(la[k], lb[k])).ToList();
            var bits = new List<string>();
            if (changed.Count > 0) bits.Add("changed " + Names(changed));
            if (added.Count > 0) bits.Add("added " + Names(added));
            if (removed.Count > 0) bits.Add("removed " + Names(removed));
            if (bits.Count > 0)
                parts.Add($"labels.{language}: " + string.Join(", ", bits));
        }

        return parts.Count == 0 ? "no content changes" : string.Join("; ", parts);
    }

    private static List<string> ChangedKeys(JsonObject? a, JsonObject? b, string? ignore = null)
    {
        a ??= new JsonObject();
        b ??= new JsonObject();
        return a.Select(p => p.Key).Union(b.Select(p => p.Key))
            .Where(k => !string.Equals(k, ignore, StringComparison.Ordinal))
            .Where(k => !JsonNode.DeepEquals(a[k], b[k]))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();
    }

    private static string? DiffById(JsonArray? a, JsonArray? b)
    {
        if (JsonNode.DeepEquals(a, b))
            return null;

        static Dictionary<string, JsonNode?> Index(JsonArray? array)
        {
            var map = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
            if (array is null)
                return map;
            for (var i = 0; i < array.Count; i++)
            {
                var id = (array[i] as JsonObject)?["id"]?.ToString() ?? "#" + i;
                map[id] = array[i];
            }

            return map;
        }

        var ia = Index(a);
        var ib = Index(b);
        var added = ib.Keys.Except(ia.Keys).ToList();
        var removed = ia.Keys.Except(ib.Keys).ToList();
        var changed = ia.Keys.Intersect(ib.Keys).Where(k => !JsonNode.DeepEquals(ia[k], ib[k])).ToList();
        var bits = new List<string>();
        if (changed.Count > 0) bits.Add("changed " + Names(changed));
        if (added.Count > 0) bits.Add("added " + Names(added));
        if (removed.Count > 0) bits.Add("removed " + Names(removed));
        return bits.Count == 0 ? "reordered" : string.Join(", ", bits);
    }

    private static string Names(IReadOnlyList<string> names) =>
        names.Count <= MaxNames
            ? string.Join(", ", names)
            : string.Join(", ", names.Take(MaxNames)) + $" (+{names.Count - MaxNames})";
}
