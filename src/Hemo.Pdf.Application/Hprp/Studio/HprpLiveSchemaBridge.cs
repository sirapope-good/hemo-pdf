using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Library;
using Hemo.Pdf.Core.Models.Hemosheet;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Application.Hprp.Studio;

/// <summary>What the bridge needs from the Studio request.</summary>
public sealed class HprpLiveSchemaRequest
{
    /// <summary>Caller's <c>Authorization</c> header, forwarded to Web.Api as-is.</summary>
    public string? Authorization { get; init; }

    /// <summary>Tenant forwarded as <c>X-Tenant-Code</c>.</summary>
    public string? TenantCode { get; init; }

    /// <summary>Skip the cache (<c>?refresh=true</c>).</summary>
    public bool Refresh { get; init; }

    /// <summary>Sample report data (raw or already enriched): examples, computed branches and fallback field discovery.</summary>
    public JsonElement? Sample { get; init; }

    /// <summary>Thai field descriptions (<see cref="HprpFieldDescriptions"/>).</summary>
    public IReadOnlyDictionary<string, string>? Descriptions { get; init; }
}

/// <summary>Short-TTL cache of the backend schema (per tenant + caller token), shared by every request.</summary>
public sealed class HprpLiveSchemaCache
{
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>How long a live BE schema is reused (default 60 s).</summary>
    public TimeSpan Ttl { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>How long a failed BE fetch is remembered before the next try (default 15 s).</summary>
    public TimeSpan FailureTtl { get; set; } = TimeSpan.FromSeconds(15);

    public TimeProvider Time { get; set; } = TimeProvider.System;

    internal bool TryGet(string key, out Entry entry)
    {
        if (_entries.TryGetValue(key, out entry!)
            && Time.GetUtcNow() - entry.FetchedAt < (entry.Schema is null ? FailureTtl : Ttl))
            return true;
        entry = null!;
        return false;
    }

    internal Entry Set(string key, JsonObject? schema, string? error)
    {
        var entry = new Entry(schema, error, Time.GetUtcNow());
        _entries[key] = entry;
        return entry;
    }

    public void Clear() => _entries.Clear();

    internal sealed record Entry(JsonObject? Schema, string? Error, DateTimeOffset FetchedAt);
}

/// <summary>
/// HEM-1074 live schema bridge (BE -> Hemo-PDF -> HPRP Studio) for the <c>hemosheet-record</c> adapter.
/// <list type="number">
/// <item>Backend fields: <c>GET api/Hemodialysis/report-data/schema</c> on Web.Api with the caller's
/// <c>Authorization</c> + <c>X-Tenant-Code</c> (cached <see cref="HprpLiveSchemaCache.Ttl"/>, bypassed by <c>refresh</c>),
/// <c>source = backend-live</c>.</item>
/// <item>When server fetch is off / Web.Api is not configured / the call fails: reflection over
/// <see cref="HemosheetReportViewModel"/> (the same DTO shape Hemo-PDF deserializes) plus fields seen in the sample,
/// <c>source = local-model-fallback</c>. Never 404.</item>
/// <item>Computed branches Hemo-PDF adds while printing (<c>defaultForm.*</c>, <c>thaiur.*</c>) are appended with
/// <c>origin = computed</c> (backend fields carry <c>origin = backend</c>); their named check arrays carry the fixed item
/// names as <c>dynamicKeys</c> so <c>[name=...]</c> binds are validated.</item>
/// </list>
/// </summary>
public sealed class HprpLiveSchemaBridge
{
    public const string BackendSchemaPath = "api/Hemodialysis/report-data/schema";
    public const string SourceBackendLive = "backend-live";
    public const string SourceLocalFallback = "local-model-fallback";
    public const string OriginBackend = "backend";
    public const string OriginComputed = "computed";
    public const string ComputedKeySource = "hemo-pdf-fixed-list";

    private const int MaxDepth = 6;
    private const int MaxFields = 2000;

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly Lazy<JsonArray> LocalModelFields = new(() => ReflectFields(typeof(HemosheetReportViewModel)));

    private readonly IHemosheetReportDataClient _client;
    private readonly HemoPdfOptions _options;
    private readonly HprpLiveSchemaCache _cache;
    private readonly ILogger<HprpLiveSchemaBridge>? _logger;

    public HprpLiveSchemaBridge(
        IHemosheetReportDataClient client,
        IOptions<HemoPdfOptions> options,
        HprpLiveSchemaCache cache,
        ILogger<HprpLiveSchemaBridge>? logger = null)
    {
        _client = client;
        _options = options.Value;
        _cache = cache;
        _logger = logger;
    }

    /// <summary>Backend call timeout (Studio falls back to the local model after this).</summary>
    public TimeSpan BackendTimeout { get; set; } = TimeSpan.FromSeconds(5);

    public static bool Handles(string? dataAdapterId) =>
        string.Equals(dataAdapterId?.Trim(), HprpDataAdapterIds.HemosheetRecord, StringComparison.OrdinalIgnoreCase);

    /// <summary>Full schema JSON for Studio (fresh object per call).</summary>
    public async Task<JsonObject> GetHemosheetSchemaAsync(HprpLiveSchemaRequest request, CancellationToken cancellationToken)
    {
        var serverFetch = _options.UseServerFetch && !string.IsNullOrWhiteSpace(_options.WebApi?.BaseUrl);
        string? fallbackReason = null;
        HprpLiveSchemaCache.Entry? entry = null;
        var cached = false;
        if (serverFetch)
        {
            var key = CacheKey(request);
            if (!request.Refresh && _cache.TryGet(key, out var hit))
            {
                entry = hit;
                cached = true;
            }
            else
            {
                entry = await FetchBackendAsync(key, request, cancellationToken);
            }

            if (entry.Schema is null)
                fallbackReason = "backend-unreachable";
        }
        else
        {
            fallbackReason = _options.UseServerFetch ? "webapi-baseurl-missing" : "server-fetch-off";
        }

        var sample = request.Sample is { ValueKind: JsonValueKind.Object } s ? s : (JsonElement?)null;
        var live = entry?.Schema is not null;
        var result = new JsonObject();
        JsonArray fields;
        if (live)
        {
            var backend = (JsonObject)entry!.Schema!.DeepClone();
            fields = backend["fields"] as JsonArray ?? [];
            backend.Remove("fields");
            foreach (var (name, value) in backend.ToList())
            {
                backend.Remove(name);
                result[name] = value;
            }
        }
        else
        {
            fields = (JsonArray)LocalModelFields.Value.DeepClone();
            if (sample is { } raw)
                MergeInto(fields, SampleFields(raw, OriginBackend, "ข้อมูลจาก sample (Sample data)", request.Descriptions, skipRoots: ComputedRoots));
            result["adapterId"] = HprpDataAdapterIds.HemosheetRecord;
            result["dataAdapter"] = HprpDataAdapterIds.HemosheetRecord;
            result["displayName"] = "Clinical-03 Hemodialysis record (local model fallback)";
            result["generatedFrom"] = typeof(HemosheetReportViewModel).FullName;
        }

        // A BE field named like a computed root would shadow it; computed branches are always Hemo-PDF's.
        foreach (var root in ComputedRoots)
        {
            var clash = fields.OfType<JsonObject>().FirstOrDefault(f => string.Equals((string?)f["path"], root, StringComparison.OrdinalIgnoreCase));
            if (clash is not null)
                fields.Remove(clash);
        }

        foreach (var field in Flatten(fields))
        {
            field["origin"] ??= OriginBackend;
            field["kind"] ??= KindOf((string?)field["type"]);
        }

        if (sample is { } examples)
            FillExamples(fields, examples, request.Descriptions);

        AppendComputed(fields, sample, request.Descriptions);

        var source = live ? SourceBackendLive : SourceLocalFallback;
        result["adapterId"] ??= HprpDataAdapterIds.HemosheetRecord;
        result["dataAdapter"] = HprpDataAdapterIds.HemosheetRecord;
        result["source"] = source;
        result["authoritative"] = true;
        var backendVersion = live ? (string?)result["schemaVersion"] : null;
        result["schemaVersion"] = live ? backendVersion : "local-" + Version(fields);
        result["schemaStatus"] = new JsonObject
        {
            ["source"] = source,
            ["live"] = live,
            ["cached"] = cached,
            ["fetchedAtUtc"] = (entry?.FetchedAt ?? _cache.Time.GetUtcNow()).ToString("O"),
            ["cacheTtlSeconds"] = (int)_cache.Ttl.TotalSeconds,
            ["backendSchemaVersion"] = backendVersion,
            ["fallbackReason"] = fallbackReason,
            ["backendError"] = entry?.Error,
        };
        result["fields"] = fields;
        return result;
    }

    /// <summary>Catalog for strict validation (same content Studio sees).</summary>
    public async Task<HprpSchemaCatalog> GetCatalogAsync(HprpLiveSchemaRequest request, CancellationToken cancellationToken)
    {
        var schema = await GetHemosheetSchemaAsync(request, cancellationToken);
        return HprpSchemaCatalog.FromSchema(JsonSerializer.SerializeToElement(schema));
    }

    private static readonly string[] ComputedRoots =
    [
        Hemo.Pdf.Sections.Default.DefaultDesignerFields.RootKey,
        Hemo.Pdf.Sections.ThaiUr.ThaiUrDesignerFields.RootKey,
        Hemo.Pdf.Sections.Rama.RamaDesignerFields.RootKey,
    ];

    private async Task<HprpLiveSchemaCache.Entry> FetchBackendAsync(
        string key,
        HprpLiveSchemaRequest request,
        CancellationToken cancellationToken)
    {
        string error;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(BackendTimeout);
            var json = await _client.GetRelativePathAsync(BackendSchemaPath, request.Authorization, request.TenantCode ?? "", timeout.Token);
            if (JsonNode.Parse(json.GetRawText()) is JsonObject schema
                && schema["fields"] is JsonArray { Count: > 0 })
            {
                return _cache.Set(key, schema, null);
            }

            error = "Backend schema response has no fields.";
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            error = $"Backend schema timed out after {BackendTimeout.TotalSeconds:0.#}s.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = ex.GetType().Name + ": " + ex.Message;
        }

        _logger?.LogWarning("HPRP live schema: Web.Api {Path} unavailable ({Error}); using the local model fallback.", BackendSchemaPath, error);
        return _cache.Set(key, null, error);
    }

    private static string CacheKey(HprpLiveSchemaRequest request)
    {
        var auth = string.IsNullOrWhiteSpace(request.Authorization)
            ? "-"
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Authorization.Trim())), 0, 8);
        return (request.TenantCode ?? "").Trim().ToLowerInvariant() + "|" + auth;
    }

    // ---- computed branches (defaultForm.*, thaiur.*) ----

    private static void AppendComputed(JsonArray fields, JsonElement? sample, IReadOnlyDictionary<string, string>? descriptions)
    {
        JsonElement enriched;
        try
        {
            using var empty = JsonDocument.Parse("{}");
            enriched = Hemo.Pdf.Sections.ThaiUr.ThaiUrDesignerFields.Enrich(sample ?? empty.RootElement.Clone());
        }
        catch (Exception)
        {
            return;
        }

        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (descriptions is not null)
        {
            foreach (var (k, v) in descriptions)
                merged[k] = v;
        }

        foreach (var (k, v) in Hemo.Pdf.Sections.ThaiUr.ThaiUrDesignerFields.Descriptions)
            merged.TryAdd(k, v);

        var groups = new Dictionary<string, (string Label, string Group)>(StringComparer.OrdinalIgnoreCase)
        {
            [Hemo.Pdf.Sections.Default.DefaultDesignerFields.RootKey] =
                ("Default form (คำนวณโดย Hemo-PDF)", "คำนวณโดย Hemo-PDF — Default form (defaultForm.*)"),
            [Hemo.Pdf.Sections.ThaiUr.ThaiUrDesignerFields.RootKey] =
                ("ThaiUR form (คำนวณโดย Hemo-PDF)", "คำนวณโดย Hemo-PDF — ThaiUR form (thaiur.*)"),
            [Hemo.Pdf.Sections.Rama.RamaDesignerFields.RootKey] =
                ("RAMA form (คำนวณโดย Hemo-PDF)", "คำนวณโดย Hemo-PDF — RAMA form (rama.*)"),
        };

        foreach (var root in ComputedRoots)
        {
            if (enriched.ValueKind != JsonValueKind.Object || !enriched.TryGetProperty(root, out var branch) || branch.ValueKind != JsonValueKind.Object)
                continue;
            var count = 0;
            var (label, group) = groups[root];
            var rootNode = new JsonObject
            {
                ["path"] = root,
                ["label"] = label,
                ["type"] = "object",
                ["kind"] = "object",
                ["group"] = group,
                ["origin"] = OriginComputed,
                ["description"] = HprpFieldDescriptions.Describe(merged, root, root),
                ["children"] = Derive(branch, root, null, 1, ref count, OriginComputed, group, merged, computed: true),
            };
            AddDeclaredComputed(rootNode, root, group, merged);
            fields.Add(rootNode);
        }
    }

    /// <summary>
    /// Computed fields that only exist for some records (e.g. <c>defaultForm.fluid.boxSub</c> only for HDF) are
    /// missing from a single sample; the declared field list (descriptions) adds them so they are never "unknown".
    /// </summary>
    private static void AddDeclaredComputed(JsonObject rootNode, string root, string group, IReadOnlyDictionary<string, string> declared)
    {
        foreach (var (key, text) in declared)
        {
            if (key.Contains('[') || !key.StartsWith(root + ".", StringComparison.OrdinalIgnoreCase))
                continue;
            var segments = key[(root.Length + 1)..].Split('.', StringSplitOptions.RemoveEmptyEntries);
            var parent = rootNode;
            var path = root;
            for (var i = 0; i < segments.Length; i++)
            {
                path += "." + segments[i];
                var last = i == segments.Length - 1;
                if (parent["children"] is not JsonArray children)
                {
                    if (parent["kind"]?.GetValue<string>() is "array" or "scalar" or "boolean" or "date")
                        break; // declared under a leaf/array: nothing to add
                    children = [];
                    parent["children"] = children;
                }

                var existing = children.OfType<JsonObject>()
                    .FirstOrDefault(c => string.Equals((string?)c["path"], path, StringComparison.OrdinalIgnoreCase));
                if (existing is null)
                {
                    existing = new JsonObject
                    {
                        ["path"] = path,
                        ["label"] = segments[i],
                        ["type"] = last ? "string" : "object",
                        ["kind"] = last ? "scalar" : "object",
                        ["group"] = group,
                        ["origin"] = OriginComputed,
                    };
                    if (last)
                        existing["description"] = text;
                    children.Add(existing);
                }

                parent = existing;
            }
        }
    }

    // ---- sample-derived fields (fallback discovery + computed branches) ----

    private static JsonArray SampleFields(
        JsonElement sample,
        string origin,
        string group,
        IReadOnlyDictionary<string, string>? descriptions,
        IReadOnlyCollection<string>? skipRoots = null)
    {
        var count = 0;
        var list = new JsonArray();
        foreach (var node in Derive(sample, "", null, 0, ref count, origin, group, descriptions, computed: false).OfType<JsonObject>().ToList())
        {
            var path = (string?)node["path"];
            if (skipRoots is not null && skipRoots.Contains(path ?? "", StringComparer.OrdinalIgnoreCase))
                continue;
            node.Parent?.AsArray().Remove(node);
            list.Add(node);
        }

        return list;
    }

    private static JsonArray Derive(
        JsonElement element,
        string prefix,
        string? arrayRoot,
        int depth,
        ref int count,
        string origin,
        string group,
        IReadOnlyDictionary<string, string>? descriptions,
        bool computed)
    {
        var list = new JsonArray();
        if (element.ValueKind != JsonValueKind.Object || depth > MaxDepth)
            return list;
        foreach (var property in element.EnumerateObject())
        {
            if (++count > MaxFields)
                break;
            var path = prefix.Length == 0 ? property.Name : prefix + "." + property.Name;
            var value = property.Value;
            var field = new JsonObject
            {
                ["path"] = path,
                ["label"] = Humanize(property.Name),
                ["group"] = group,
                ["origin"] = origin,
            };
            var description = HprpFieldDescriptions.Describe(descriptions, path, property.Name);
            if (description is not null)
                field["description"] = description;
            if (arrayRoot is not null)
                field["arrayRoot"] = arrayRoot;

            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    field["type"] = "object";
                    field["kind"] = "object";
                    field["children"] = Derive(value, path, arrayRoot, depth + 1, ref count, origin, group, descriptions, computed);
                    break;
                case JsonValueKind.Array:
                    field["type"] = "array";
                    field["kind"] = "array";
                    field["itemPath"] = path + "[]";
                    field["example"] = value.GetArrayLength() + " รายการ";
                    var items = value.EnumerateArray().ToList();
                    var first = items.FirstOrDefault(i => i.ValueKind == JsonValueKind.Object);
                    if (first.ValueKind == JsonValueKind.Object)
                    {
                        field["children"] = Derive(first, path + "[]", path, depth + 1, ref count, origin, group, descriptions, computed);
                        if (computed && items.All(i => i.ValueKind == JsonValueKind.Object && i.TryGetProperty("yesNo", out _)))
                        {
                            var keys = items
                                .Select(i => i.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null)
                                .Where(n => !string.IsNullOrWhiteSpace(n))
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .Select(n => (JsonNode)JsonValue.Create(n)!)
                                .ToArray();
                            if (keys.Length > 0)
                            {
                                field["dynamicKeys"] = new JsonArray(keys);
                                field["dynamicKeySource"] = ComputedKeySource;
                                field["dynamicKeysComplete"] = true;
                            }
                        }
                    }
                    else if (items.Count > 0)
                    {
                        field["itemType"] = TypeOf(items[0]);
                    }

                    break;
                default:
                    field["type"] = TypeOf(value);
                    field["kind"] = KindOf(TypeOf(value), property.Name);
                    var example = HprpFieldDescriptions.Example(value, property.Name);
                    if (!string.IsNullOrEmpty(example))
                        field["example"] = example;
                    break;
            }

            list.Add(field);
        }

        return list;
    }

    // ---- local model reflection (fallback when Web.Api is off) ----

    internal static JsonArray ReflectFields(Type root)
    {
        var count = 0;
        return Reflect(root, "", null, 0, new HashSet<Type> { root }, ref count);
    }

    private static JsonArray Reflect(Type type, string prefix, string? arrayRoot, int depth, HashSet<Type> onPath, ref int count)
    {
        var list = new JsonArray();
        if (depth >= MaxDepth)
            return list;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(p => p.MetadataToken))
        {
            if (!property.CanRead || !property.CanWrite || property.GetIndexParameters().Length > 0)
                continue;
            if (property.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always })
                continue;
            if (++count > MaxFields)
                break;
            var name = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            var path = prefix.Length == 0 ? name : prefix + "." + name;
            var valueType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            var field = new JsonObject
            {
                ["path"] = path,
                ["label"] = Humanize(property.Name),
                ["group"] = "HemoPro report-data (local model)",
                ["origin"] = OriginBackend,
            };
            if (arrayRoot is not null)
                field["arrayRoot"] = arrayRoot;

            if (DictionaryValue(valueType) is not null)
            {
                field["type"] = "object";
                field["kind"] = "object";
                field["openKeys"] = true;
            }
            else if (Primitive(valueType) is { } primitive)
            {
                field["type"] = primitive;
                field["kind"] = KindOf(primitive, property.Name);
                if (valueType.IsEnum)
                    field["enumValues"] = new JsonArray(Enum.GetNames(valueType).Select(n => (JsonNode)JsonValue.Create(n)!).ToArray());
            }
            else if (ItemType(valueType) is { } item)
            {
                field["type"] = "array";
                field["kind"] = "array";
                field["itemPath"] = path + "[]";
                var itemType = Nullable.GetUnderlyingType(item) ?? item;
                if (Primitive(itemType) is { } itemPrimitive)
                {
                    field["itemType"] = itemPrimitive;
                }
                else if (onPath.Add(itemType))
                {
                    field["children"] = Reflect(itemType, path + "[]", path, depth + 1, onPath, ref count);
                    onPath.Remove(itemType);
                }
            }
            else
            {
                field["type"] = "object";
                field["kind"] = "object";
                if (onPath.Add(valueType))
                {
                    field["children"] = Reflect(valueType, path, arrayRoot, depth + 1, onPath, ref count);
                    onPath.Remove(valueType);
                }
            }

            list.Add(field);
        }

        return list;
    }

    private static Type? DictionaryValue(Type type)
    {
        var dictionary = type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(Dictionary<,>)
                || type.GetGenericTypeDefinition() == typeof(IDictionary<,>)
                || type.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>))
            ? type
            : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>));
        return dictionary?.GetGenericArguments()[1];
    }

    private static Type? ItemType(Type type)
    {
        if (type == typeof(string))
            return null;
        if (type.IsArray)
            return type.GetElementType();
        var enumerable = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            ? type
            : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        return enumerable?.GetGenericArguments()[0];
    }

    private static string? Primitive(Type type)
    {
        if (type == typeof(string) || type == typeof(Guid) || type == typeof(char) || type == typeof(TimeSpan) || type == typeof(TimeOnly) || type == typeof(object))
            return "string";
        if (type == typeof(bool))
            return "boolean";
        if (type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly))
            return "date";
        if (type.IsEnum || type.IsPrimitive || type == typeof(decimal))
            return "number";
        return null;
    }

    // ---- helpers ----

    private static void FillExamples(JsonArray fields, JsonElement sample, IReadOnlyDictionary<string, string>? descriptions)
    {
        foreach (var field in Flatten(fields))
        {
            var path = (string?)field["path"];
            if (string.IsNullOrWhiteSpace(path))
                continue;
            var leaf = path.Split('.').Last().Replace("[]", "", StringComparison.Ordinal);
            if (field["description"] is null && HprpFieldDescriptions.Describe(descriptions, path, leaf) is { } description)
                field["description"] = description;
            if (field["example"] is not null || (string?)field["kind"] is "object" or "array")
                continue;
            var value = HprpJsonPath.Select(sample, path.Replace("[]", "[0]", StringComparison.Ordinal));
            if (value is { } v && HprpFieldDescriptions.Example(v, leaf) is { Length: > 0 } example)
                field["example"] = example;
        }
    }

    /// <summary>Adds fields of <paramref name="extra"/> missing from <paramref name="target"/> (by path, recursive).</summary>
    internal static void MergeInto(JsonArray target, JsonArray extra)
    {
        foreach (var node in extra.OfType<JsonObject>().ToList())
        {
            var path = (string?)node["path"];
            var existing = target.OfType<JsonObject>().FirstOrDefault(f => string.Equals((string?)f["path"], path, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                target.Add(node.DeepClone());
                continue;
            }

            if (node["children"] is JsonArray more && more.Count > 0)
            {
                if (existing["children"] is not JsonArray children)
                {
                    children = [];
                    existing["children"] = children;
                }

                MergeInto(children, more);
            }
        }
    }

    internal static IEnumerable<JsonObject> Flatten(JsonArray fields)
    {
        foreach (var field in fields.OfType<JsonObject>())
        {
            yield return field;
            if (field["children"] is JsonArray children)
            {
                foreach (var child in Flatten(children))
                    yield return child;
            }
        }
    }

    private static string TypeOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => "number",
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Object => "object",
        JsonValueKind.Array => "array",
        _ => "string",
    };

    private static string KindOf(string? type, string? name = null) => type switch
    {
        "array" => "array",
        "object" => "object",
        "boolean" => "boolean",
        "date" => "date",
        _ => name is not null && (name.EndsWith("Base64", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "logo", StringComparison.OrdinalIgnoreCase))
            ? "image"
            : "scalar",
    };

    private static string Version(JsonArray fields)
    {
        var text = string.Join("\n", Flatten(fields).Select(f => (string?)f["path"] + ":" + (string?)f["type"]));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 6).ToLowerInvariant();
    }

    private static string Humanize(string name)
    {
        if (string.IsNullOrEmpty(name))
            return name;
        var sb = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (i > 0 && char.IsUpper(c) && char.IsLower(name[i - 1]))
                sb.Append(' ');
            sb.Append(i == 0 ? char.ToUpperInvariant(c) : c);
        }

        return sb.ToString();
    }
}
