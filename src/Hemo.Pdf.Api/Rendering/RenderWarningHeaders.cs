using System.Text.Json;
using Hemo.Pdf.Core.Rendering;

namespace Hemo.Pdf.Api;

/// <summary>Response headers carrying <see cref="RenderWarning"/>s from <c>POST /api/hprp/preview</c>.</summary>
public static class RenderWarningHeaders
{
    public const string Count = "X-Hprp-Render-Warning-Count";
    public const string List = "X-Hprp-Render-Warnings";
    public const int MaxListed = 20;
    private const int MaxField = 40;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize(IReadOnlyList<RenderWarning> warnings)
    {
        var items = warnings.Take(MaxListed).Select(w => new
        {
            kind = w.Kind,
            element = Cut(w.Element),
            column = Cut(w.Column),
            row = Cut(w.Row),
            // Review fix 2: bind paths / width counts are layout facts, not patient data (clamped text stays out).
            text = w.Kind is RenderWarnings.KindBindMissing or RenderWarnings.KindColumnWidthsMismatch ? Cut(w.Text) : null,
        });
        return JsonSerializer.Serialize(items, Json);
    }

    private static string? Cut(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return value;
        var clean = value.Replace("\u200B", "", StringComparison.Ordinal).ReplaceLineEndings(" ").Trim();
        return clean.Length <= MaxField ? clean : clean[..(MaxField - 1)] + "…";
    }
}
