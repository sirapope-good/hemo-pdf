using System.Text.RegularExpressions;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Models.Hemosheet;

namespace Hemo.Pdf.Core.Hprp;

/// <summary>Where the clinical-03 template that prints came from (see <see cref="HemosheetVariantResolver.Select"/>).</summary>
public static class HemosheetTemplateSources
{
    /// <summary>HPRP Studio report assignment (tenant → template), stored in hemo-pdf.</summary>
    public const string Binding = "binding";

    /// <summary>HemoAdmin <c>reportSettings.pdfLayoutVariant</c> (legacy opt-in, kept as fallback).</summary>
    public const string LayoutVariant = "pdfLayoutVariant";

    /// <summary>C# baseline of the tenant's layout profile.</summary>
    public const string Baseline = "baseline";
}

/// <summary>Result of <see cref="HemosheetVariantResolver.Select"/>.</summary>
public sealed record HemosheetTemplateSelection(
    string Variant,
    string Source,
    string? BoundVariant = null,
    string? BindingProblem = null);

/// <summary>
/// Phase 5: which clinical-03 variant prints. Order (HEM-1074 report assignment):
/// <list type="number">
/// <item>the tenant's HPRP Studio binding (any registered designer template, no profile match needed);</item>
/// <item>HemoAdmin <c>reportSettings.pdfLayoutVariant</c>: a built-in designer variant
/// (<c>default-designer</c>, <c>thaiur-designer</c>, <c>rama-designer</c>) or a registered designer template,
/// either way matching the tenant's layout profile;</item>
/// <item>the layout profile's C# baseline.</item>
/// </list>
/// Anything missing, invalid or not installed falls through to the next step, so printing never fails on a bad
/// assignment and existing tenants print exactly as before.
/// </summary>
public static class HemosheetVariantResolver
{
    public const string DesignerSuffix = "-designer";

    /// <summary>Built-in designer variants shipped as file seeds (besides empty / <c>default</c> = baseline).</summary>
    public static readonly IReadOnlyList<string> DesignerVariants =
    [
        "default-designer",
        "thaiur-designer",
        "rama-designer",
    ];

    /// <summary>Layout-profile baselines; never a designer template key.</summary>
    public static readonly IReadOnlyList<string> BaselineVariants =
    [
        HprpTemplatePaths.DefaultVariant,
        "thaiur",
        "rama",
    ];

    private static readonly Regex SafeKey = new("^[a-z0-9][a-z0-9_-]{0,63}$", RegexOptions.CultureInvariant);

    public static bool IsDesignerVariant(string? variant) =>
        !string.IsNullOrWhiteSpace(variant)
        && DesignerVariants.Contains(variant.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Normalises a stored value against the built-in list: null for baseline (empty / "default"), the lower-case
    /// built-in designer variant id when valid, <c>false</c> for anything else. Registered (Studio-created) designer
    /// templates are accepted by <see cref="TryNormalizeTemplateKey"/> instead.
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

    /// <summary>
    /// A designer template key (variant of clinical-03): lower-case safe id, not a baseline profile variant.
    /// Built-in names and Studio-created keys (e.g. <c>newclinic</c>) both pass.
    /// </summary>
    public static bool TryNormalizeTemplateKey(string? raw, out string normalized)
    {
        normalized = (raw ?? "").Trim().ToLowerInvariant();
        return normalized.Length > 0
            && SafeKey.IsMatch(normalized)
            && !BaselineVariants.Contains(normalized, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Layout profile a built-in designer variant belongs to (null when not a built-in designer variant).</summary>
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

    /// <summary>Layout profile of a designer package: built-in name first, then <c>manifest.layoutProfile</c>.</summary>
    public static HemosheetLayoutProfile? ProfileOf(HprpPackage? package, string variant)
    {
        if (ProfileOf(variant) is { } builtIn)
            return builtIn;
        return Enum.TryParse(package?.Manifest.LayoutProfile, ignoreCase: true, out HemosheetLayoutProfile profile)
            ? profile
            : null;
    }

    /// <summary>
    /// True when <paramref name="package"/> is exactly the requested clinical-03 designer template (no silent
    /// fallback to another variant). Built-in variants only need designer mode (as before); registered templates
    /// must also carry the designer-variant role and the hemosheet data contract (<c>dataAdapter</c>).
    /// </summary>
    public static bool IsUsableDesignerTemplate(HprpPackage? package, string variant, out string? problem)
    {
        problem = null;
        if (package is null)
        {
            problem = $"template '{variant}' is not installed";
            return false;
        }

        if (!string.Equals(HprpTemplatePaths.NormalizeVariant(package.Manifest.Variant), variant, StringComparison.OrdinalIgnoreCase))
        {
            problem = $"template '{variant}' is not installed (store fell back to '{HprpTemplatePaths.NormalizeVariant(package.Manifest.Variant)}')";
            return false;
        }

        if (!HprpLayoutModes.IsDesigner(package.Manifest))
        {
            problem = $"template '{variant}' is not a designer layout";
            return false;
        }

        if (IsDesignerVariant(variant))
            return true;

        if (!string.Equals(package.Manifest.Ui?.Role, HprpManifestUi.RoleHemosheetDesignerVariant, StringComparison.OrdinalIgnoreCase))
        {
            problem = $"template '{variant}' does not have role '{HprpManifestUi.RoleHemosheetDesignerVariant}'";
            return false;
        }

        if (!string.Equals(package.Manifest.DataAdapter, HprpDataAdapterIds.HemosheetRecord, StringComparison.OrdinalIgnoreCase))
        {
            problem = $"template '{variant}' uses data adapter '{package.Manifest.DataAdapter}', not '{HprpDataAdapterIds.HemosheetRecord}'";
            return false;
        }

        return true;
    }

    /// <summary>Package variant to load for <paramref name="profile"/> and the tenant's requested designer variant.</summary>
    public static string Resolve(
        IHprpTemplateStore? templates,
        string tenantCode,
        string templateId,
        HemosheetLayoutProfile profile,
        string? requestedVariant) =>
        Select(templates, tenantCode, templateId, profile, requestedVariant).Variant;

    /// <summary>Binding → pdfLayoutVariant → profile baseline, with where the result came from.</summary>
    public static HemosheetTemplateSelection Select(
        IHprpTemplateStore? templates,
        string tenantCode,
        string templateId,
        HemosheetLayoutProfile profile,
        string? requestedVariant)
    {
        var baseline = HprpTemplatePaths.FromLayoutProfile(profile);
        var engineId = ClinicalReportCatalog.ResolveEngineTemplateId(templateId ?? "");
        string? bound = null;
        string? bindingProblem = null;

        if (templates is not null)
        {
            string? raw = null;
            try
            {
                raw = templates.TryGetReportBinding(tenantCode ?? "", engineId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                bindingProblem = "report assignment lookup failed: " + ex.Message;
            }

            if (!string.IsNullOrWhiteSpace(raw))
            {
                if (!TryNormalizeTemplateKey(raw, out var key))
                {
                    bound = raw.Trim();
                    bindingProblem = $"assigned template key '{bound}' is invalid";
                }
                else
                {
                    bound = key;
                    var package = templates.TryGetCached(tenantCode ?? "", engineId, key);
                    if (IsUsableDesignerTemplate(package, key, out var problem))
                        return new HemosheetTemplateSelection(key, HemosheetTemplateSources.Binding, bound);
                    bindingProblem = problem;
                }
            }

            if (bindingProblem is not null)
                templates.ReportBindingProblem(tenantCode ?? "", engineId, bound ?? "", bindingProblem);
        }

        var requested = TryLayoutVariant(templates, tenantCode ?? "", engineId, profile, requestedVariant);
        return requested is not null
            ? new HemosheetTemplateSelection(requested, HemosheetTemplateSources.LayoutVariant, bound, bindingProblem)
            : new HemosheetTemplateSelection(baseline, HemosheetTemplateSources.Baseline, bound, bindingProblem);
    }

    private static string? TryLayoutVariant(
        IHprpTemplateStore? templates,
        string tenantCode,
        string engineId,
        HemosheetLayoutProfile profile,
        string? requestedVariant)
    {
        if (string.IsNullOrWhiteSpace(requestedVariant) || HprpTemplatePaths.IsDefaultVariant(requestedVariant))
            return null;
        if (!TryNormalizeTemplateKey(requestedVariant, out var key))
            return null;

        var package = templates?.TryGetCached(tenantCode, engineId, key);
        if (!IsUsableDesignerTemplate(package, key, out _))
            return null;

        // Legacy opt-in keeps the profile match (built-in name, else manifest.layoutProfile).
        return ProfileOf(package, key) == profile ? key : null;
    }
}
