using System.Collections.Concurrent;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Hprp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Application.Hprp.Store;

/// <summary>Where a resolved package came from.</summary>
public sealed class HprpResolvedTemplate
{
    public required HprpPackage Package { get; init; }

    /// <summary><c>tenant</c>, <c>global</c> (DB layers) or <c>file</c> (assets/templates seed / packages).</summary>
    public required string Layer { get; init; }

    public required string Variant { get; init; }
    public string TenantCode { get; init; } = "";
    public HprpTemplateRevision? Revision { get; init; }
}

/// <summary>
/// Resolution: tenant override (DB) &gt; edited default/variant (DB, global) &gt; file seed.
/// Each step is tried for the requested variant first, then for <c>default</c> — the same variant
/// fallback the file store already applies.
/// </summary>
public sealed class LayeredHprpTemplateStore : IHprpTemplateStore
{
    public const string FileLayer = "file";

    private readonly FileHprpTemplateStore _files;
    private readonly IHprpTemplateRevisionStore _revisions;
    private readonly ILogger<LayeredHprpTemplateStore>? _logger;
    private readonly TimeSpan _ttl;
    private readonly ConcurrentDictionary<HprpLayerKey, CachedHead> _heads = new();
    private CachedList? _activeHeads;
    private readonly IHprpReportBindingStore? _bindings;
    private CachedBindings? _bindingState;
    private readonly ConcurrentDictionary<string, DateTime> _bindingProblemLogged = new(StringComparer.Ordinal);

    public LayeredHprpTemplateStore(
        FileHprpTemplateStore files,
        IHprpTemplateRevisionStore revisions,
        IOptions<HprpTemplateDbOptions> options,
        ILogger<LayeredHprpTemplateStore>? logger = null,
        IHprpReportBindingStore? bindings = null)
    {
        _files = files;
        _revisions = revisions;
        _logger = logger;
        _bindings = bindings;
        _ttl = TimeSpan.FromSeconds(Math.Max(0, options.Value.CacheSeconds));
    }

    public FileHprpTemplateStore Files => _files;

    public HprpPackage? TryGetCached(string tenantCode, string templateId, string? variant = null) =>
        Resolve(tenantCode, templateId, variant)?.Package;

    public HprpResolvedTemplate? Resolve(
        string? tenantCode,
        string templateId,
        string? variant,
        bool includeTenant = true,
        bool includeGlobal = true)
    {
        if (string.IsNullOrWhiteSpace(templateId))
            return null;

        var id = ClinicalReportCatalog.ResolveEngineTemplateId(templateId.Trim());
        var requested = HprpTemplatePaths.NormalizeVariant(variant);
        var tenant = TenantCodeNormalizer.Normalize(tenantCode);
        var candidates = HprpTemplatePaths.IsDefaultVariant(requested)
            ? new[] { HprpTemplatePaths.DefaultVariant }
            : new[] { requested, HprpTemplatePaths.DefaultVariant };

        foreach (var candidate in candidates)
        {
            if (includeTenant && tenant.Length > 0
                && TryHead(new HprpLayerKey(id, candidate, tenant)) is { } tenantHit)
                return tenantHit;

            if (includeGlobal && TryHead(new HprpLayerKey(id, candidate, "")) is { } globalHit)
                return globalHit;

            if (_files.TryGetExact(id, candidate) is { } exact)
                return new HprpResolvedTemplate { Package = exact, Layer = FileLayer, Variant = candidate };
        }

        var fallback = _files.TryGetCached(tenant, id, requested);
        return fallback is null
            ? null
            : new HprpResolvedTemplate
            {
                Package = fallback,
                Layer = FileLayer,
                Variant = HprpTemplatePaths.NormalizeVariant(fallback.Manifest.Variant),
            };
    }

    /// <summary>Sample payload stored with the resolved DB revision (DB-only templates have no sample.json).</summary>
    public System.Text.Json.JsonElement? TryGetSample(string? tenantCode, string templateId, string? variant = null) =>
        HprpPackageJson.ReadSample(Resolve(tenantCode, templateId, variant)?.Revision?.Content);

    /// <summary>True when the id exists anywhere: file seed, or any DB layer (resets included).</summary>
    public bool TemplateIdExists(string templateId)
    {
        var id = ClinicalReportCatalog.ResolveEngineTemplateId((templateId ?? "").Trim());
        if (_files.ListCachedPackages().Any(p => string.Equals(p.Manifest.Id, id, StringComparison.OrdinalIgnoreCase)))
            return true;
        return _revisions.ListLayerHeads().Any(h => string.Equals(h.TemplateId, id, StringComparison.OrdinalIgnoreCase));
    }

    public Task<HprpPackage?> GetAsync(string tenantCode, string templateId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(TryGetCached(tenantCode, templateId));
    }

    public Task SaveTenantOverrideAsync(string tenantCode, string templateId, Stream zipStream, CancellationToken cancellationToken = default) =>
        _files.SaveTenantOverrideAsync(tenantCode, templateId, zipStream, cancellationToken);

    public Task DeleteTenantOverrideAsync(string tenantCode, string templateId, CancellationToken cancellationToken = default) =>
        _files.DeleteTenantOverrideAsync(tenantCode, templateId, cancellationToken);

    public IReadOnlyList<HprpManifest> ListDefaultManifests()
    {
        var byId = _files.ListDefaultManifests().ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, package) in GlobalHeads())
        {
            if (HprpTemplatePaths.IsDefaultVariant(key.Variant) || !byId.ContainsKey(key.TemplateId))
                byId[key.TemplateId] = package.Manifest;
        }

        return byId.Values.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public IReadOnlyList<HprpManifest> ListLayoutProfiles(string? role = null)
    {
        var target = string.IsNullOrWhiteSpace(role) ? HprpManifestUi.RoleHemosheetLayoutProfile : role.Trim();
        return ListCachedPackages()
            .Select(p => p.Manifest)
            .Where(m => string.Equals(m.Ui?.Role, target, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.Ui?.SortOrder ?? 0)
            .ThenBy(m => m.Variant ?? "", StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>File packages with global DB edits applied (tenant overrides are not listed here).</summary>
    public IReadOnlyList<HprpPackage> ListCachedPackages()
    {
        var map = new Dictionary<string, HprpPackage>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in _files.ListCachedPackages())
            map[HprpTemplatePaths.CacheKey(package.Manifest.Id, package.Manifest.Variant)] = package;
        foreach (var (key, package) in GlobalHeads())
            map[HprpTemplatePaths.CacheKey(key.TemplateId, key.Variant)] = package;

        return map.Values
            .OrderBy(p => p.Manifest.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Manifest.Variant ?? "", StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Every stored layer: file packages (default and variants) plus every active DB head, global and tenant
    /// (HEM-1074 Phase 4 library usage tracking). Invalid DB revisions are skipped like at render time.
    /// </summary>
    public IReadOnlyList<HprpResolvedTemplate> ListAllLayers()
    {
        var list = new List<HprpResolvedTemplate>();
        foreach (var package in _files.ListCachedPackages())
        {
            list.Add(new HprpResolvedTemplate
            {
                Package = package,
                Layer = FileLayer,
                Variant = HprpTemplatePaths.NormalizeVariant(package.Manifest.Variant),
            });
        }

        foreach (var head in ActiveHeads())
        {
            var resolved = TryHead(head.Key);
            if (resolved is not null)
                list.Add(resolved);
        }

        return list;
    }

    public bool HasTenantOverride(string tenantCode, string templateId)
    {
        var tenant = TenantCodeNormalizer.Normalize(tenantCode);
        if (tenant.Length == 0)
            return false;
        var id = ClinicalReportCatalog.ResolveEngineTemplateId(templateId);
        return ActiveHeads().Any(h =>
            string.Equals(h.TenantCode, tenant, StringComparison.Ordinal)
            && string.Equals(h.TemplateId, id, StringComparison.OrdinalIgnoreCase));
    }

    public void Invalidate()
    {
        _files.Invalidate();
        _heads.Clear();
        _activeHeads = null;
        _bindingState = null;
    }

    /// <summary>HEM-1074: drop the cached report assignments (after a Studio write on this instance).</summary>
    public void InvalidateBindings() => _bindingState = null;

    /// <summary>
    /// Report assignment for (tenant, report) — cached like the DB heads (<c>TemplateDb:CacheSeconds</c>), so other
    /// instances see a change within the TTL. A failing DB read keeps serving the last known state.
    /// </summary>
    public string? TryGetReportBinding(string tenantCode, string templateId)
    {
        if (_bindings is null)
            return null;
        var tenant = TenantCodeNormalizer.Normalize(tenantCode);
        if (tenant.Length == 0)
            return null;
        var id = ClinicalReportCatalog.ResolveEngineTemplateId((templateId ?? "").Trim());
        return BindingState().TryGetValue(BindingKey(tenant, id), out var binding) ? binding.Variant : null;
    }

    /// <summary>Active (non-cleared) report assignments, from the cache.</summary>
    public IReadOnlyList<HprpReportBinding> ListReportBindings() =>
        _bindings is null ? [] : BindingState().Values.OrderBy(b => b.TenantCode, StringComparer.Ordinal).ThenBy(b => b.ReportId, StringComparer.Ordinal).ToList();

    public void ReportBindingProblem(string tenantCode, string templateId, string variant, string problem)
    {
        // Logged at most once per TTL window per (tenant, report, variant, problem): prints keep falling back quietly.
        var key = $"{tenantCode}|{templateId}|{variant}|{problem}";
        var now = DateTime.UtcNow;
        if (_bindingProblemLogged.TryGetValue(key, out var until) && until > now)
            return;
        _bindingProblemLogged[key] = now + (_ttl > TimeSpan.Zero ? _ttl : TimeSpan.FromSeconds(15));
        _logger?.LogWarning(
            "HPRP report assignment for tenant {Tenant} / {Report} → '{Variant}' cannot be used ({Problem}); printing falls back to pdfLayoutVariant / profile baseline",
            tenantCode, templateId, variant, problem);
    }

    private static string BindingKey(string tenant, string reportId) => tenant + "|" + reportId.ToLowerInvariant();

    private IReadOnlyDictionary<string, HprpReportBinding> BindingState()
    {
        var now = DateTime.UtcNow;
        var cached = _bindingState;
        if (cached is not null && cached.ExpiresUtc > now)
            return cached.Items;

        try
        {
            var items = _bindings!.ListState()
                .Where(b => !b.IsCleared)
                .GroupBy(b => BindingKey(b.TenantCode, b.ReportId))
                .ToDictionary(g => g.Key, g => g.OrderByDescending(b => b.Id).First(), StringComparer.Ordinal);
            _bindingState = new CachedBindings(items, now + _ttl);
            return items;
        }
        catch (Exception ex) when (cached is not null)
        {
            _logger?.LogError(ex, "HPRP report assignment listing failed; serving last known assignments");
            return cached.Items;
        }
    }

    public void InvalidateLayer(HprpLayerKey key)
    {
        _heads.TryRemove(key, out _);
        _activeHeads = null;
    }

    private HprpResolvedTemplate? TryHead(HprpLayerKey key)
    {
        var now = DateTime.UtcNow;
        if (_heads.TryGetValue(key, out var cached) && cached.ExpiresUtc > now)
            return cached.Resolved;

        HprpResolvedTemplate? resolved;
        try
        {
            resolved = Load(key);
        }
        catch (Exception ex) when (cached is not null)
        {
            _logger?.LogError(ex, "HPRP template DB read failed for {Layer}; serving last known value", key);
            return cached.Resolved;
        }

        _heads[key] = new CachedHead(resolved, now + _ttl);
        return resolved;
    }

    private HprpResolvedTemplate? Load(HprpLayerKey key)
    {
        var head = _revisions.GetHead(key);
        if (head is null || head.Content is null || head.Action == HprpRevisionActions.Reset)
            return null;

        var package = ToPackage(head);
        return package is null
            ? null
            : new HprpResolvedTemplate
            {
                Package = package,
                Layer = key.Scope,
                Variant = key.Variant,
                TenantCode = key.TenantCode,
                Revision = head,
            };
    }

    private HprpPackage? ToPackage(HprpTemplateRevision head)
    {
        try
        {
            var package = HprpPackageJson.Deserialize(head.Content!, SourcePath(head));
            var validation = HprpValidator.Validate(package);
            if (validation.IsValid)
                return package;

            _logger?.LogWarning(
                "HPRP revision {Id} ({Layer}) is invalid for this engine and is skipped: {Errors}",
                head.Id, head.Key, string.Join(" ", validation.Errors));
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            _logger?.LogWarning(ex, "HPRP revision {Id} ({Layer}) could not be read and is skipped", head.Id, head.Key);
        }

        return null;
    }

    public static string SourcePath(HprpTemplateRevision revision) =>
        $"db:{revision.TemplateId}/{revision.Variant}/{(revision.Key.IsTenantOverride ? "tenant:" + revision.TenantCode : "global")}#r{revision.Revision}";

    private IEnumerable<(HprpLayerKey Key, HprpPackage Package)> GlobalHeads()
    {
        var now = DateTime.UtcNow;
        foreach (var head in ActiveHeads().Where(h => !h.Key.IsTenantOverride))
        {
            HprpResolvedTemplate? resolved;
            if (_heads.TryGetValue(head.Key, out var cached) && cached.ExpiresUtc > now)
            {
                resolved = cached.Resolved;
            }
            else
            {
                var package = ToPackage(head);
                resolved = package is null
                    ? null
                    : new HprpResolvedTemplate
                    {
                        Package = package,
                        Layer = head.Key.Scope,
                        Variant = head.Variant,
                        Revision = head,
                    };
                _heads[head.Key] = new CachedHead(resolved, now + _ttl);
            }

            if (resolved is not null)
                yield return (head.Key, resolved.Package);
        }
    }

    private IReadOnlyList<HprpTemplateRevision> ActiveHeads()
    {
        var now = DateTime.UtcNow;
        var cached = _activeHeads;
        if (cached is not null && cached.ExpiresUtc > now)
            return cached.Items;

        try
        {
            var items = _revisions.ListActiveHeads();
            _activeHeads = new CachedList(items, now + _ttl);
            return items;
        }
        catch (Exception ex) when (cached is not null)
        {
            _logger?.LogError(ex, "HPRP template DB listing failed; serving last known heads");
            return cached.Items;
        }
    }

    private sealed record CachedHead(HprpResolvedTemplate? Resolved, DateTime ExpiresUtc);

    private sealed record CachedBindings(IReadOnlyDictionary<string, HprpReportBinding> Items, DateTime ExpiresUtc);

    private sealed record CachedList(IReadOnlyList<HprpTemplateRevision> Items, DateTime ExpiresUtc);
}
