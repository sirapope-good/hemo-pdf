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

    /// <summary>Copy of <paramref name="package"/> with <c>manifest.version</c> replaced.</summary>
    public static HprpPackage WithVersion(HprpPackage package, string version)
    {
        var node = JsonSerializer.SerializeToNode(HprpStudioPackageDto.FromPackage(package), Options)!.AsObject();
        node["manifest"]!.AsObject()["version"] = version;
        var dto = node.Deserialize<HprpStudioPackageDto>(Options)
            ?? throw new InvalidOperationException("Could not copy the package.");
        return dto.ToPackage(package.SourcePath);
    }

    public static JsonNode? ToNode(HprpPackage? package) =>
        package is null ? null : JsonSerializer.SerializeToNode(HprpStudioPackageDto.FromPackage(package), Options);
}

/// <summary>Semantic-ish <c>major.minor.patch</c> handling for <c>manifest.version</c>.</summary>
public static class HprpPackageVersion
{
    public const string Initial = "1.0.0";

    public static int[] Parse(string? version)
    {
        var parts = (version ?? "").Trim().TrimStart('v', 'V').Split('.', StringSplitOptions.RemoveEmptyEntries);
        var numbers = new int[3];
        for (var i = 0; i < 3; i++)
            numbers[i] = i < parts.Length && int.TryParse(new string(parts[i].TakeWhile(char.IsDigit).ToArray()), out var n) ? n : 0;
        return numbers;
    }

    public static int Compare(string? a, string? b)
    {
        var x = Parse(a);
        var y = Parse(b);
        for (var i = 0; i < 3; i++)
        {
            var c = x[i].CompareTo(y[i]);
            if (c != 0)
                return c;
        }

        return 0;
    }

    public static string Max(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a))
            return string.IsNullOrWhiteSpace(b) ? Initial : Normalize(b);
        if (string.IsNullOrWhiteSpace(b))
            return Normalize(a);
        return Compare(a, b) >= 0 ? Normalize(a) : Normalize(b);
    }

    public static string BumpPatch(string? version)
    {
        var v = Parse(Normalize(version));
        return $"{v[0]}.{v[1]}.{v[2] + 1}";
    }

    /// <summary>Version recorded in an edit-log summary ("…; version 1.0.3 → 1.0.4" / "…; version 1.0.0").</summary>
    public static string? FromChangeSummary(string? summary)
    {
        if (string.IsNullOrEmpty(summary))
            return null;
        var match = System.Text.RegularExpressions.Regex.Match(summary, @"version (?:\S+ → )?(\d+\.\d+\.\d+)\s*$");
        return match.Success ? match.Groups[1].Value : null;
    }

    public static string Normalize(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return Initial;
        var v = Parse(version);
        return $"{v[0]}.{v[1]}.{v[2]}";
    }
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
        // manifest.version is bumped on every write and reported separately.
        var manifest = ChangedKeys(a["manifest"] as JsonObject, b["manifest"] as JsonObject, ignore: "version");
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
