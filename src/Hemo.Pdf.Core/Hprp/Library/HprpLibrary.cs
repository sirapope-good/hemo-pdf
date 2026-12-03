using System.Text.Json;
using System.Text.Json.Serialization;
using Hemo.Pdf.Core.Hprp.Table;

namespace Hemo.Pdf.Core.Hprp.Library;

/// <summary>
/// Shared library kinds (HEM-1074 Phase 4). Values match the existing Studio routes
/// (<c>/api/hprp/presets/{kind}</c>) and the file seed folders (<c>presets/{kind}</c>).
/// </summary>
public static class HprpLibraryKinds
{
    public const string Tables = "tables";
    public const string Headers = "headers";
    public const string Fragments = "fragments";

    public static readonly IReadOnlyList<string> All = [Tables, Headers, Fragments];

    /// <summary>Accepts plural or singular (<c>table</c>, <c>header</c>, <c>fragment</c>); null when unknown.</summary>
    public static string? Normalize(string? kind)
    {
        var k = (kind ?? "").Trim().ToLowerInvariant();
        return k switch
        {
            "tables" or "table" => Tables,
            "headers" or "header" => Headers,
            "fragments" or "fragment" => Fragments,
            _ => null,
        };
    }
}

/// <summary>
/// Provenance stamp on a designer element that came from the library. Tables and headers are referenced by id
/// (<c>presetId</c> / <c>preset</c>) and follow library edits; fragments are copied into the layout at insert
/// time, so <c>libraryRef</c> is the only link back to the library item (used for usage tracking).
/// </summary>
public sealed class HprpLibraryRef
{
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = "";

    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    /// <summary>Library revision that was inserted (informational).</summary>
    [JsonPropertyName("revision")]
    public int? Revision { get; init; }
}

/// <summary>A library item carried inside a <c>.hprp</c> (<c>library/{kind}/{id}.json</c> + <c>library/index.json</c>).</summary>
public sealed class HprpEmbeddedLibraryItem
{
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = "";

    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("displayName")]
    public string? DisplayName { get; init; }

    [JsonPropertyName("category")]
    public string? Category { get; init; }

    /// <summary>Library revision on the exporting machine (null for file seeds).</summary>
    [JsonPropertyName("revision")]
    public int? Revision { get; init; }

    /// <summary>SHA-256 of the canonical content (see <see cref="HprpLibraryContent.Hash"/>).</summary>
    [JsonPropertyName("contentSha256")]
    public string? ContentSha256 { get; init; }

    /// <summary>The preset JSON itself (not written into index.json).</summary>
    [JsonIgnore]
    public JsonElement Content { get; init; }
}

/// <summary>One place in a layout that points at a library item.</summary>
public sealed record HprpLibraryReference(string Kind, string Id, string ElementPath, string Via);

public static class HprpLibraryReferences
{
    public const string ViaPresetId = "presetId";
    public const string ViaHeaderPreset = "preset";
    public const string ViaLibraryRef = "libraryRef";

    /// <summary>
    /// Library references of a designer layout: <c>header.preset</c> (unless an inline <c>headerPreset</c> is
    /// set), <c>config-table.presetId</c> (unless an inline <c>tablePreset</c> wins), and <c>libraryRef</c>.
    /// Children of groups are included. <paramref name="canonicalHeaderId"/> maps legacy header ids.
    /// </summary>
    public static IReadOnlyList<HprpLibraryReference> Collect(
        HprpLayout layout,
        Func<string, string>? canonicalHeaderId = null)
    {
        var list = new List<HprpLibraryReference>();
        for (var i = 0; i < layout.Elements.Count; i++)
            Visit(layout.Elements[i], $"layout.elements[{i}]", list, canonicalHeaderId, 0);
        return list;
    }

    /// <summary>Distinct (kind, id) pairs.</summary>
    public static IReadOnlyList<(string Kind, string Id)> Distinct(IEnumerable<HprpLibraryReference> references) =>
        references
            .Select(r => (r.Kind, r.Id))
            .Distinct(new KindIdComparer())
            .OrderBy(r => r.Kind, StringComparer.Ordinal)
            .ThenBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>True when the inline table preset is complete enough that <c>presetId</c> is not used to render.</summary>
    public static bool InlineTableWins(HprpDesignerElement element) =>
        element.TablePreset is not null
        && (!string.IsNullOrWhiteSpace(element.TablePreset.Id) || element.TablePreset.Columns is { Count: > 0 });

    private static void Visit(
        HprpDesignerElement element,
        string path,
        List<HprpLibraryReference> list,
        Func<string, string>? canonicalHeaderId,
        int depth)
    {
        var type = element.Type?.Trim() ?? "";
        if (string.Equals(type, HprpDesignerElementTypes.Header, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(element.Preset)
            && element.HeaderPreset is null)
        {
            var id = element.Preset.Trim();
            list.Add(new(HprpLibraryKinds.Headers, canonicalHeaderId?.Invoke(id) ?? id, path + ".preset", ViaHeaderPreset));
        }

        if (string.Equals(type, HprpDesignerElementTypes.ConfigTable, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(element.PresetId)
            && !InlineTableWins(element))
        {
            list.Add(new(HprpLibraryKinds.Tables, element.PresetId.Trim(), path + ".presetId", ViaPresetId));
        }

        if (element.LibraryRef is { } libraryRef
            && HprpLibraryKinds.Normalize(libraryRef.Kind) is { } refKind
            && !string.IsNullOrWhiteSpace(libraryRef.Id))
        {
            var id = libraryRef.Id.Trim();
            if (refKind == HprpLibraryKinds.Headers && canonicalHeaderId is not null)
                id = canonicalHeaderId(id);
            list.Add(new(refKind, id, path + ".libraryRef", ViaLibraryRef));
        }

        if (element.Children is { Count: > 0 } children && depth < 4)
        {
            for (var c = 0; c < children.Count; c++)
                Visit(children[c], $"{path}.children[{c}]", list, canonicalHeaderId, depth + 1);
        }
    }

    private sealed class KindIdComparer : IEqualityComparer<(string Kind, string Id)>
    {
        public bool Equals((string Kind, string Id) x, (string Kind, string Id) y) =>
            string.Equals(x.Kind, y.Kind, StringComparison.Ordinal)
            && string.Equals(x.Id, y.Id, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Kind, string Id) obj) =>
            HashCode.Combine(obj.Kind, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Id));
    }
}

/// <summary>Canonical JSON for library content: compact, keys as written, so equal content hashes equal.</summary>
public static class HprpLibraryContent
{
    private static readonly JsonSerializerOptions Compact = new(HprpJson.Options) { WriteIndented = false };

    public static string Canonical(JsonElement content) =>
        JsonSerializer.Serialize(System.Text.Json.Nodes.JsonNode.Parse(content.GetRawText()), Compact);

    public static string Hash(JsonElement content) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Canonical(content)))).ToLowerInvariant();

    /// <summary>Content equality ignoring formatting and property order.</summary>
    public static bool SameContent(JsonElement a, JsonElement b) =>
        System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse(a.GetRawText()),
            System.Text.Json.Nodes.JsonNode.Parse(b.GetRawText()));
}
