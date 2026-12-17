namespace Hemo.Pdf.Application.Hprp.Store;

public static class HprpRevisionActions
{
    public const string Save = "save";
    public const string Revert = "revert";

    /// <summary>Layer removed: resolution falls through to the next layer (global edit or file seed).</summary>
    public const string Reset = "reset";
}

/// <summary>
/// Layer key. <see cref="TenantCode"/> empty = global layer (edited default/variant for every tenant);
/// non-empty = tenant override.
/// </summary>
public readonly record struct HprpLayerKey(string TemplateId, string Variant, string TenantCode)
{
    public bool IsTenantOverride => !string.IsNullOrEmpty(TenantCode);

    public string Scope => IsTenantOverride ? HprpLayerScopes.Tenant : HprpLayerScopes.Global;

    public override string ToString() =>
        $"{TemplateId}/{Variant}/{(IsTenantOverride ? "tenant:" + TenantCode : "global")}";
}

public static class HprpLayerScopes
{
    public const string Global = "global";
    public const string Tenant = "tenant";
}

public sealed class HprpTemplateRevision
{
    public long Id { get; init; }
    public required string TemplateId { get; init; }
    public required string Variant { get; init; }

    /// <summary>Empty for the global layer.</summary>
    public string TenantCode { get; init; } = "";

    public int Revision { get; init; }
    public required string Action { get; init; }

    /// <summary>Package JSON (<c>{manifest, layout, labels}</c>). Null for <see cref="HprpRevisionActions.Reset"/>.</summary>
    public string? Content { get; init; }

    public string? ContentSha256 { get; init; }

    /// <summary>For revert: the revision number whose content was restored.</summary>
    public int? SourceRevision { get; init; }

    public string ChangeSummary { get; init; } = "";
    public string? Note { get; init; }
    public required string CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }

    public HprpLayerKey Key => new(TemplateId, Variant, TenantCode);
    public string Scope => Key.Scope;
}

public sealed class HprpRevisionQuery
{
    public string? TemplateId { get; init; }
    public string? Variant { get; init; }

    /// <summary>Exact tenant code. Use <see cref="Scope"/> = global to list only global-layer revisions.</summary>
    public string? TenantCode { get; init; }

    public string? Scope { get; init; }
    public string? CreatedBy { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
    public int Skip { get; init; }
    public int Take { get; init; } = 50;
}

public sealed class HprpNewRevision
{
    public required HprpLayerKey Key { get; init; }
    public required string Action { get; init; }
    public string? Content { get; init; }
    public int? SourceRevision { get; init; }
    public string ChangeSummary { get; init; } = "";
    public string? Note { get; init; }
    public required string CreatedBy { get; init; }

    /// <summary>
    /// HEM-1074 publish: when set, the layer's pending draft is closed (publish marker appended) in the SAME database
    /// transaction as the revision insert, so a crash can never leave a published revision next to a still-pending
    /// draft (which a retry would publish twice).
    /// </summary>
    public HprpDraftClose? CloseDraft { get; init; }
}

/// <summary>HEM-1074: the draft a publish closes; the store verifies it is still the layer's pending draft.</summary>
public sealed class HprpDraftClose
{
    /// <summary>Id of the draft entry being published. Publishing fails (nothing written) when it is no longer the
    /// layer's latest pending draft (already published, discarded or replaced by a newer draft).</summary>
    public required long ExpectedDraftId { get; init; }

    public required string CreatedBy { get; init; }
}
