using Hemo.Pdf.Application.Hprp.Store;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Application.Hprp.Library;

/// <summary>
/// DB layer the preset stores put on top of their file seeds (HEM-1074 Phase 4). Registered only when the
/// template DB is enabled; without it the stores behave exactly as before (files only).
/// </summary>
public interface IHprpLibraryOverlay
{
    /// <summary>Head revision of every DB item of <paramref name="kind"/>, content included, archived included.</summary>
    IReadOnlyList<HprpLibraryRevision> Heads(string kind);

    void Invalidate();
}

/// <summary>
/// Cached library heads (TTL = <see cref="HprpTemplateDbOptions.CacheSeconds"/>, invalidated by local writes).
/// Fails open: if the DB is unreachable the last known heads are served, or none (file seeds only).
/// </summary>
public sealed class HprpLibraryHeadCache : IHprpLibraryOverlay
{
    private readonly IHprpLibraryStore _store;
    private readonly ILogger<HprpLibraryHeadCache>? _logger;
    private readonly TimeSpan _ttl;
    private Snapshot? _snapshot;

    public HprpLibraryHeadCache(
        IHprpLibraryStore store,
        IOptions<HprpTemplateDbOptions> options,
        ILogger<HprpLibraryHeadCache>? logger = null)
    {
        _store = store;
        _logger = logger;
        _ttl = TimeSpan.FromSeconds(Math.Max(0, options.Value.CacheSeconds));
    }

    public IReadOnlyList<HprpLibraryRevision> Heads(string kind)
    {
        var snapshot = Load();
        return snapshot.ByKind.TryGetValue(kind, out var list) ? list : [];
    }

    public void Invalidate() => _snapshot = null;

    private Snapshot Load()
    {
        var now = DateTime.UtcNow;
        var cached = _snapshot;
        if (cached is not null && cached.ExpiresUtc > now)
            return cached;

        try
        {
            var heads = _store.ListHeads(includeContent: true);
            var snapshot = new Snapshot(
                heads.GroupBy(h => h.Kind, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => (IReadOnlyList<HprpLibraryRevision>)g.ToList(), StringComparer.Ordinal),
                now + _ttl);
            _snapshot = snapshot;
            return snapshot;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "HPRP library DB read failed; serving {State}", cached is null ? "file seeds only" : "last known heads");
            return cached ?? new Snapshot(new Dictionary<string, IReadOnlyList<HprpLibraryRevision>>(), now + TimeSpan.FromSeconds(5));
        }
    }

    private sealed record Snapshot(IReadOnlyDictionary<string, IReadOnlyList<HprpLibraryRevision>> ByKind, DateTime ExpiresUtc);
}

/// <summary>Merges DB heads over file presets for the three preset stores.</summary>
internal static class HprpLibraryOverlayMerge
{
    /// <summary>Active DB heads replace file presets; archived heads hide them (pickers).</summary>
    public static void ApplyActive<T>(
        Dictionary<string, T> map,
        IHprpLibraryOverlay? overlay,
        string kind,
        Func<string, T?> parse)
        where T : class
    {
        if (overlay is null)
            return;
        foreach (var head in overlay.Heads(kind))
        {
            if (head.IsArchived)
            {
                map.Remove(head.ItemId);
                continue;
            }

            if (head.Content is not null && parse(head.Content) is { } preset)
                map[head.ItemId] = preset;
        }
    }

    /// <summary>Every DB head (archived included) so templates that still reference an archived item render.</summary>
    public static void ApplyAll<T>(
        Dictionary<string, T> map,
        IHprpLibraryOverlay? overlay,
        string kind,
        Func<string, T?> parse)
        where T : class
    {
        if (overlay is null)
            return;
        foreach (var head in overlay.Heads(kind))
        {
            if (head.Content is not null && parse(head.Content) is { } preset)
                map[head.ItemId] = preset;
        }
    }

    public static T? TryGet<T>(IHprpLibraryOverlay? overlay, string kind, string id, Func<string, T?> parse)
        where T : class
    {
        if (overlay is null)
            return null;
        var head = overlay.Heads(kind).FirstOrDefault(h => string.Equals(h.ItemId, id, StringComparison.OrdinalIgnoreCase));
        return head?.Content is null ? null : parse(head.Content);
    }
}
