using Hemo.Pdf.Application.Hprp.Store;
using Hemo.Pdf.Core.Constants;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Application.Hprp.Studio;

/// <summary>How an enablement value was decided for one template × tenant cell.</summary>
public static class HprpEnablementSources
{
    /// <summary>Explicit row for the tenant.</summary>
    public const string Tenant = "tenant";

    /// <summary>Row for '' (default for all tenants).</summary>
    public const string Default = "default";

    /// <summary>No row at all: enabled (keeps today's behaviour for every existing template).</summary>
    public const string Implicit = "implicit";
}

public readonly record struct HprpEnablementDecision(bool Enabled, string Source, HprpEnablementEntry? Entry);

/// <summary>
/// Template × tenant enablement (Phase 3). Resolution: tenant row &gt; default row ('') &gt; enabled.
/// Reads are cached (TemplateDb:CacheSeconds) and fail open — a DB outage never hides reports that worked before.
/// </summary>
public sealed class HprpTemplateEnablementService
{
    private readonly IHprpStudioDirectoryStore _store;
    private readonly ILogger<HprpTemplateEnablementService>? _logger;
    private readonly TimeSpan _ttl;
    private Cached? _cache;

    public HprpTemplateEnablementService(
        IHprpStudioDirectoryStore store,
        IOptions<HprpTemplateDbOptions> options,
        ILogger<HprpTemplateEnablementService>? logger = null)
    {
        _store = store;
        _logger = logger;
        _ttl = TimeSpan.FromSeconds(Math.Max(0, options.Value.CacheSeconds));
    }

    public IReadOnlyList<HprpEnablementEntry> State()
    {
        var now = DateTime.UtcNow;
        var cached = _cache;
        if (cached is not null && cached.ExpiresUtc > now)
            return cached.Items;

        try
        {
            var items = _store.ListEnablementState();
            _cache = new Cached(items, now + _ttl);
            return items;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "HPRP enablement read failed; {Fallback}", cached is null ? "treating all templates as enabled" : "serving last known state");
            return cached?.Items ?? [];
        }
    }

    public HprpEnablementDecision Evaluate(string? tenantCode, string templateId)
    {
        var id = ClinicalReportCatalog.ResolveEngineTemplateId((templateId ?? "").Trim());
        var tenant = TenantCodeNormalizer.Normalize(tenantCode);
        HprpEnablementEntry? fallback = null;
        foreach (var entry in State())
        {
            if (!string.Equals(entry.TemplateId, id, StringComparison.OrdinalIgnoreCase))
                continue;
            if (tenant.Length > 0 && string.Equals(entry.TenantCode, tenant, StringComparison.Ordinal))
                return new HprpEnablementDecision(entry.Enabled, HprpEnablementSources.Tenant, entry);
            if (entry.TenantCode.Length == 0)
                fallback = entry;
        }

        return fallback is null
            ? new HprpEnablementDecision(true, HprpEnablementSources.Implicit, null)
            : new HprpEnablementDecision(fallback.Enabled, HprpEnablementSources.Default, fallback);
    }

    public bool IsEnabled(string? tenantCode, string templateId) => Evaluate(tenantCode, templateId).Enabled;

    /// <param name="tenantCode">null or empty = the default for every tenant.</param>
    public HprpEnablementEntry Set(string templateId, string? tenantCode, bool enabled, string user, string? note = null)
    {
        var scoped = string.IsNullOrWhiteSpace(tenantCode) ? HprpLayerScopes.Global : HprpLayerScopes.Tenant;
        var key = HprpTemplateEditService.CreateKey(templateId, null, scoped, tenantCode);
        var entry = _store.AppendEnablement(key.TemplateId, key.TenantCode, enabled, User(user), note);
        _cache = null;
        return entry;
    }

    public IReadOnlyList<HprpEnablementEntry> Log(string? templateId, string? tenantCode, int take)
    {
        string? tenant = tenantCode is null
            ? null
            : string.Equals(tenantCode.Trim(), "default", StringComparison.OrdinalIgnoreCase) || tenantCode.Trim().Length == 0
                ? ""
                : TenantCodeNormalizer.Normalize(tenantCode);
        var id = string.IsNullOrWhiteSpace(templateId) ? null : ClinicalReportCatalog.ResolveEngineTemplateId(templateId.Trim());
        return _store.ListEnablementLog(id, tenant, take);
    }

    public void Invalidate() => _cache = null;

    internal static string User(string? user)
    {
        var value = string.IsNullOrWhiteSpace(user) ? "unknown" : user.Trim();
        return value.Length > 256 ? value[..256] : value;
    }

    private sealed record Cached(IReadOnlyList<HprpEnablementEntry> Items, DateTime ExpiresUtc);
}
