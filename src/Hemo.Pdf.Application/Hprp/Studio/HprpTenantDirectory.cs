using System.Text.Json;
using System.Text.RegularExpressions;
using Hemo.Pdf.Application.Hprp.Store;
using Hemo.Pdf.Branding;
using Hemo.Pdf.Core.Exceptions;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Application.Hprp.Studio;

public static class HprpTenantSources
{
    /// <summary>assets/branding/{tenant}.json</summary>
    public const string Branding = "branding";

    /// <summary>Added by an admin in Studio (hprp_tenant_registry).</summary>
    public const string Manual = "manual";

    /// <summary>Has a tenant override revision.</summary>
    public const string Revisions = "revisions";

    /// <summary>Has an enablement row.</summary>
    public const string Enablement = "enablement";

    /// <summary>HEM-1074 Phase 7: in the HemoAdmin master DB (authoritative).</summary>
    public const string HemoAdmin = "hemoadmin";
}

public sealed class HprpTenantInfo
{
    public required string TenantCode { get; init; }

    public string? DisplayName { get; init; }

    public required IReadOnlyList<string> Sources { get; init; }

    /// <summary>True when the tenant is only in the manual registry (so removing it is meaningful).</summary>
    public bool Removable { get; init; }

    /// <summary>HemoAdmin tenant status (<c>active</c>, <c>suspended</c>, …); null when not from HemoAdmin.</summary>
    public string? Status { get; init; }
}

/// <summary>
/// Tenants known to hemo-pdf. HemoAdmin's master DB owns the authoritative list (Phase 7: passed in by the
/// caller when available — its display names win); the directory adds branding files, the manual registry
/// and tenants seen in the DB, so local-only tenants and a HemoAdmin outage still work.
/// </summary>
public sealed class HprpTenantDirectory
{
    private static readonly Regex SafeTenant = new("^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);

    private readonly IHprpStudioDirectoryStore _store;
    private readonly IHprpTemplateRevisionStore _revisions;
    private readonly string _brandingRoot;

    public HprpTenantDirectory(
        IHprpStudioDirectoryStore store,
        IHprpTemplateRevisionStore revisions,
        IOptions<BrandingOptions> branding)
    {
        _store = store;
        _revisions = revisions;
        _brandingRoot = ResolveRoot(branding.Value.RootPath);
    }

    public IReadOnlyList<HprpTenantInfo> List(IReadOnlyList<HemoAdminTenant>? master = null)
    {
        var map = new SortedDictionary<string, (string? Name, SortedSet<string> Sources)>(StringComparer.Ordinal);
        var status = new Dictionary<string, string?>(StringComparer.Ordinal);

        void Touch(string? code, string source, string? name = null)
        {
            var normalized = TenantCodeNormalizer.Normalize(code);
            if (normalized.Length == 0 || !SafeTenant.IsMatch(normalized))
                return;
            if (!map.TryGetValue(normalized, out var entry))
                entry = (null, new SortedSet<string>(StringComparer.Ordinal));
            entry.Sources.Add(source);
            if (string.IsNullOrWhiteSpace(entry.Name) && !string.IsNullOrWhiteSpace(name))
                entry.Name = name.Trim();
            map[normalized] = entry;
        }

        foreach (var tenant in master ?? [])
        {
            Touch(tenant.TenantCode, HprpTenantSources.HemoAdmin, tenant.DisplayName);
            var normalized = TenantCodeNormalizer.Normalize(tenant.TenantCode);
            if (map.ContainsKey(normalized))
                status[normalized] = tenant.Status;
        }

        foreach (var (code, name) in BrandingTenants())
            Touch(code, HprpTenantSources.Branding, name);
        foreach (var entry in _store.ListTenantRegistry())
        {
            if (entry.Action == HprpTenantRegistryActions.Add)
                Touch(entry.TenantCode, HprpTenantSources.Manual, entry.DisplayName);
        }

        foreach (var head in _revisions.ListLayerHeads())
        {
            if (head.TenantCode.Length > 0 && head.Action != HprpRevisionActions.Reset)
                Touch(head.TenantCode, HprpTenantSources.Revisions);
        }

        foreach (var entry in _store.ListEnablementState())
        {
            if (entry.TenantCode.Length > 0)
                Touch(entry.TenantCode, HprpTenantSources.Enablement);
        }

        return map.Select(p => new HprpTenantInfo
        {
            TenantCode = p.Key,
            DisplayName = p.Value.Name,
            Sources = p.Value.Sources.ToList(),
            Removable = p.Value.Sources.Contains(HprpTenantSources.Manual),
            Status = status.GetValueOrDefault(p.Key),
        }).ToList();
    }

    public HprpTenantRegistryEntry Add(string tenantCode, string? displayName, string user)
    {
        var code = Validate(tenantCode);
        return _store.AppendTenant(code, displayName, HprpTenantRegistryActions.Add, HprpTemplateEnablementService.User(user));
    }

    /// <summary>Removes a manual registry entry (branding/DB-derived tenants stay listed while their source exists).</summary>
    public HprpTenantRegistryEntry? Remove(string tenantCode, string user)
    {
        var code = Validate(tenantCode);
        var current = _store.ListTenantRegistry().FirstOrDefault(e => e.TenantCode == code);
        if (current is null || current.Action != HprpTenantRegistryActions.Add)
            return null;
        return _store.AppendTenant(code, current.DisplayName, HprpTenantRegistryActions.Remove, HprpTemplateEnablementService.User(user));
    }

    private static string Validate(string tenantCode)
    {
        var code = TenantCodeNormalizer.Normalize(tenantCode);
        if (!SafeTenant.IsMatch(code))
            throw new PdfGenerationBadRequestException("tenantCode must match ^[a-z0-9][a-z0-9._-]{0,63}$.");
        if (code == "default")
            throw new PdfGenerationBadRequestException("'default' is reserved (it is the all-tenants column).");
        return code;
    }

    private IEnumerable<(string Code, string? Name)> BrandingTenants()
    {
        if (!Directory.Exists(_brandingRoot))
            yield break;

        foreach (var file in Directory.EnumerateFiles(_brandingRoot, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            var code = Path.GetFileNameWithoutExtension(file);
            if (string.Equals(code, "default", StringComparison.OrdinalIgnoreCase))
                continue;

            string? name = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(file), new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                });
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("displayName", out var dn)
                    && dn.ValueKind == JsonValueKind.String)
                    name = dn.GetString();
            }
            catch (JsonException)
            {
            }

            yield return (code, name);
        }
    }

    private static string ResolveRoot(string configuredPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
            return "";
        if (Path.IsPathRooted(configuredPath))
            return configuredPath;

        var candidates = new[]
        {
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, configuredPath)),
            Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), configuredPath)),
        };
        return candidates.FirstOrDefault(Directory.Exists) ?? candidates[0];
    }
}
