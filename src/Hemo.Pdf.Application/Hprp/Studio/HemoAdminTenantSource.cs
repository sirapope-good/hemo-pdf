using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Application.Hprp.Studio;

/// <summary>One tenant of the HemoAdmin master DB.</summary>
public sealed record HemoAdminTenant(string TenantCode, string? DisplayName, string? Status);

public static class HemoAdminTenantStates
{
    /// <summary>HemoAdmin BaseUrl not configured.</summary>
    public const string Off = "off";

    /// <summary>The caller is not a HemoAdmin identity (nothing to forward).</summary>
    public const string NoToken = "no-token";

    public const string Ok = "ok";

    /// <summary>HemoAdmin answered with an error / timed out; the Studio list falls back to local sources.</summary>
    public const string Error = "error";
}

public sealed record HemoAdminTenantResult(string State, IReadOnlyList<HemoAdminTenant>? Tenants, string? Error = null)
{
    public static HemoAdminTenantResult Off { get; } = new(HemoAdminTenantStates.Off, null);
    public static HemoAdminTenantResult NoToken { get; } = new(HemoAdminTenantStates.NoToken, null);
}

/// <summary>HEM-1074 Phase 7: the authoritative tenant list (HemoAdmin master DB).</summary>
public interface IHemoAdminTenantSource
{
    bool Enabled { get; }

    /// <param name="bearerToken">The caller's HemoAdmin access token (forwarded as is; Hemo-PDF holds no HemoAdmin secret).</param>
    Task<HemoAdminTenantResult> ListAsync(string? bearerToken, CancellationToken cancellationToken);
}

/// <summary>
/// Calls HemoAdmin <c>GET api/tenants</c> with the caller's token, so HemoAdmin applies its own
/// permission and region scope. Fails open: errors never break the Studio tenant list.
/// </summary>
public sealed class HemoAdminTenantSource : IHemoAdminTenantSource
{
    private readonly HttpClient _http;
    private readonly HemoAdminApiOptions _options;
    private readonly ILogger<HemoAdminTenantSource> _logger;
    private readonly HemoAdminTenantCache _cache;

    /// <remarks>Typed HttpClient = transient; the per-token cache is the singleton <see cref="HemoAdminTenantCache"/>.</remarks>
    public HemoAdminTenantSource(
        HttpClient http,
        IOptions<HemoPdfOptions> options,
        ILogger<HemoAdminTenantSource> logger,
        HemoAdminTenantCache cache)
    {
        _http = http;
        _options = options.Value.HemoAdmin;
        _logger = logger;
        _cache = cache;
    }

    public bool Enabled => _options.Enabled;

    public async Task<HemoAdminTenantResult> ListAsync(string? bearerToken, CancellationToken cancellationToken)
    {
        if (!Enabled)
            return HemoAdminTenantResult.Off;
        if (string.IsNullOrWhiteSpace(bearerToken))
            return HemoAdminTenantResult.NoToken;

        var key = CacheKey(bearerToken);
        if (_options.CacheSeconds > 0 && _cache.TryGet(key, out var cached))
            return new HemoAdminTenantResult(HemoAdminTenantStates.Ok, cached);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 1, 60)));
            using var request = new HttpRequestMessage(HttpMethod.Get, TenantsUri());
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken.Trim());
            using var response = await _http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("HemoAdmin tenant list: HTTP {Status}", (int)response.StatusCode);
                return new HemoAdminTenantResult(HemoAdminTenantStates.Error, null, $"HemoAdmin HTTP {(int)response.StatusCode}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
            var tenants = Parse(doc.RootElement);
            if (_options.CacheSeconds > 0)
                _cache.Set(key, tenants, TimeSpan.FromSeconds(_options.CacheSeconds));
            return new HemoAdminTenantResult(HemoAdminTenantStates.Ok, tenants);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
                throw;
            _logger.LogWarning("HemoAdmin tenant list failed: {Error}", ex.Message);
            return new HemoAdminTenantResult(HemoAdminTenantStates.Error, null, "HemoAdmin unreachable");
        }
    }

    /// <summary>HemoAdmin <c>TenantListItemDto[]</c> → tenants (code, displayName, status as text).</summary>
    public static IReadOnlyList<HemoAdminTenant> Parse(JsonElement root)
    {
        var list = new List<HemoAdminTenant>();
        if (root.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            var code = Text(item, "tenantCode");
            if (string.IsNullOrWhiteSpace(code))
                continue;
            var status = Status(Text(item, "status"));
            if (status == "deleted")
                continue;
            list.Add(new HemoAdminTenant(code.Trim(), Text(item, "displayName"), status));
        }

        return list;
    }

    /// <summary>HemoAdmin <c>TenantStatus</c> (camelCase strings; numbers when the enum converter is off).</summary>
    private static string? Status(string? raw) => raw?.Trim() switch
    {
        null or "" => null,
        "0" => "provisioning",
        "1" => "active",
        "2" => "suspended",
        "3" => "deleted",
        var s => s.ToLowerInvariant(),
    };

    private Uri TenantsUri()
    {
        var baseUrl = _options.BaseUrl.Trim();
        var root = new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/");
        return new Uri(root, _options.TenantsPath.TrimStart('/'));
    }

    private static string? Text(JsonElement item, string name)
    {
        foreach (var p in item.EnumerateObject())
        {
            if (!string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                continue;
            return p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString(),
                JsonValueKind.Number => p.Value.GetRawText(),
                _ => null,
            };
        }

        return null;
    }

    private string CacheKey(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_options.BaseUrl.Trim() + "\n" + token.Trim())));
}

/// <summary>Singleton per-token cache of the HemoAdmin tenant list (keys are SHA-256 hashes; tokens are not kept).</summary>
public sealed class HemoAdminTenantCache
{
    private const int MaxEntries = 256;
    private readonly ConcurrentDictionary<string, (DateTimeOffset Until, IReadOnlyList<HemoAdminTenant> Tenants)> _entries = new();

    public bool TryGet(string key, out IReadOnlyList<HemoAdminTenant> tenants)
    {
        if (_entries.TryGetValue(key, out var hit) && hit.Until > DateTimeOffset.UtcNow)
        {
            tenants = hit.Tenants;
            return true;
        }

        tenants = [];
        return false;
    }

    public void Set(string key, IReadOnlyList<HemoAdminTenant> tenants, TimeSpan ttl)
    {
        var now = DateTimeOffset.UtcNow;
        if (_entries.Count >= MaxEntries)
        {
            foreach (var entry in _entries)
            {
                if (entry.Value.Until <= now)
                    _entries.TryRemove(entry.Key, out _);
            }

            if (_entries.Count >= MaxEntries)
                _entries.Clear();
        }

        _entries[key] = (now + ttl, tenants);
    }
}