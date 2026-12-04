using Hemo.Pdf.Core.Models.Hemosheet;

namespace Hemo.Pdf.Core.Hprp;

/// <summary>
/// Phase 5: which clinical-03 variant prints. The layout profile (Default / Rama / ThaiUr) picks the
/// C# baseline; a tenant may opt into the matching designer variant (<c>default-designer</c>,
/// <c>thaiur-designer</c>, <c>rama-designer</c>) through <c>reportSettings.pdfLayoutVariant</c>.
/// Anything missing, unknown, mismatching the profile, or without an installed designer package
/// keeps the baseline, so existing tenants print exactly as before.
/// </summary>
public static class HemosheetVariantResolver
{
    public const string DesignerSuffix = "-designer";

    /// <summary>Allowed <c>pdfLayoutVariant</c> values (besides empty / <c>default</c> = baseline).</summary>
    public static readonly IReadOnlyList<string> DesignerVariants =
    [
        "default-designer",
        "thaiur-designer",
        "rama-designer",
    ];

    public static bool IsDesignerVariant(string? variant) =>
        !string.IsNullOrWhiteSpace(variant)
        && DesignerVariants.Contains(variant.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Normalises a stored value: null for baseline (empty / "default"), the lower-case designer
    /// variant id when valid, <c>false</c> for anything else.
    /// </summary>
    public static bool TryNormalize(string? raw, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(raw) || HprpTemplatePaths.IsDefaultVariant(raw))
            return true;
        if (!IsDesignerVariant(raw))
            return false;
        normalized = raw.Trim().ToLowerInvariant();
        return true;
    }

    /// <summary>Layout profile a designer variant belongs to (null when not a designer variant).</summary>
    public static HemosheetLayoutProfile? ProfileOf(string? variant)
    {
        if (!IsDesignerVariant(variant))
            return null;
        return variant!.Trim().ToLowerInvariant() switch
        {
            "thaiur-designer" => HemosheetLayoutProfile.ThaiUr,
            "rama-designer" => HemosheetLayoutProfile.Rama,
            _ => HemosheetLayoutProfile.Default,
        };
    }

    /// <summary>Package variant to load for <paramref name="profile"/> and the tenant's requested designer variant.</summary>
    public static string Resolve(
        IHprpTemplateStore? templates,
        string tenantCode,
        string templateId,
        HemosheetLayoutProfile profile,
        string? requestedVariant)
    {
        var baseline = HprpTemplatePaths.FromLayoutProfile(profile);
        if (!TryNormalize(requestedVariant, out var normalized) || normalized is null)
            return baseline;
        if (ProfileOf(normalized) != profile)
            return baseline;

        var package = templates?.TryGetCached(tenantCode, templateId, normalized);
        return package is not null && HprpLayoutModes.IsDesigner(package.Manifest)
            ? normalized
            : baseline;
    }
}
