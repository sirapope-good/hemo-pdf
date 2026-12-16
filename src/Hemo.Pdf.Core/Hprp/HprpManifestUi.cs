using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hemo.Pdf.Core.Hprp;

/// <summary>
/// FE-facing metadata in <c>manifest.json</c> so the Reports menu / picker
/// can stay generic (no hard-coded clinical-01…16 map on the client).
/// </summary>
public sealed class HprpManifestUi
{
    public static readonly IReadOnlySet<string> EntryModes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "hemosheetList",
        "patient",
        "patientMonth",
        "patientYear",
        "unitDateRound",
        "unitMonth",
    };

    public static readonly IReadOnlySet<string> ParameterSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "route",
        "query",
        "constant",
        "default",
    };

    public static readonly IReadOnlySet<string> Generators = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "today",
        "lastMonths",
    };

    public const string RoleHemosheetLayoutProfile = "hemosheetLayoutProfile";

    /// <summary>
    /// Phase 5: clinical-03 designer variants a tenant may pick (HemoAdmin, after choosing the PDF
    /// engine). Listed separately from <see cref="RoleHemosheetLayoutProfile"/> so the baseline
    /// layout-profile dropdown (Default / Rama / Thai UR) never changes.
    /// </summary>
    public const string RoleHemosheetDesignerVariant = "hemosheetDesignerVariant";

    public static readonly IReadOnlySet<string> Roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        RoleHemosheetLayoutProfile,
        RoleHemosheetDesignerVariant,
    };

    /// <summary>When set, this package is a selectable layout (e.g. HemoAdmin hemosheet dropdown).</summary>
    [JsonPropertyName("role")]
    public string? Role { get; init; }

    /// <summary>Dropdown label. Catalog still uses <see cref="HprpManifest.DisplayName"/>.</summary>
    [JsonPropertyName("profileLabel")]
    public string? ProfileLabel { get; init; }

    [JsonPropertyName("entryMode")]
    public string EntryMode { get; init; } = "patient";

    [JsonPropertyName("menuGroup")]
    public string MenuGroup { get; init; } = "clinical";

    /// <summary>
    /// HEM-1074: template key this designer template was copied from ("save as new template"); informational.
    /// </summary>
    [JsonPropertyName("basedOn")]
    public string? BasedOn { get; init; }

    [JsonPropertyName("sortOrder")]
    public int SortOrder { get; init; }

    [JsonPropertyName("visibleInMenu")]
    public bool VisibleInMenu { get; init; } = true;

    /// <summary>
    /// Optional Web.Api path template for convention fetch, e.g.
    /// <c>api/Patients/{patientId}/reports/{templateId}/report-data</c>.
    /// </summary>
    [JsonPropertyName("reportDataPath")]
    public string? ReportDataPath { get; init; }

    public IList<HprpUiParameterSpec> Parameters { get; init; } = new List<HprpUiParameterSpec>();
}

public sealed class HprpUiParameterSpec
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    /// <summary><c>route</c> | <c>query</c> | <c>constant</c> | <c>default</c></summary>
    [JsonPropertyName("source")]
    public string Source { get; init; } = "route";

    [JsonPropertyName("routeKey")]
    public string? RouteKey { get; init; }

    [JsonPropertyName("format")]
    public string? Format { get; init; }

    [JsonPropertyName("generator")]
    public string? Generator { get; init; }

    [JsonPropertyName("months")]
    public int? Months { get; init; }

    [JsonPropertyName("required")]
    public bool Required { get; init; }

    /// <summary>Constant value when <see cref="Source"/> is <c>constant</c>.</summary>
    [JsonPropertyName("value")]
    public JsonElement Value { get; init; }
}
