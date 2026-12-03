namespace Hemo.Pdf.Core.Hprp;

public sealed class HprpPackage
{
    public required HprpManifest Manifest { get; init; }
    public required HprpLayout Layout { get; init; }
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> LabelsByLanguage { get; init; } =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

    public string SourcePath { get; init; } = "";

    /// <summary>
    /// Library items embedded in a portable <c>.hprp</c> (HEM-1074 Phase 4, <c>library/</c> folder in the ZIP).
    /// Empty for folder templates and DB revisions; the runtime resolves presets from the shared library.
    /// </summary>
    public IReadOnlyList<Library.HprpEmbeddedLibraryItem> EmbeddedLibrary { get; init; } = [];

    /// <summary>Optional <c>sample.json</c> carried in a portable <c>.hprp</c>.</summary>
    public System.Text.Json.JsonElement? Sample { get; init; }

    public IReadOnlyDictionary<string, string> GetLabels(string? language)
    {
        var lang = string.IsNullOrWhiteSpace(language) ? "th" : language.Trim();
        if (LabelsByLanguage.TryGetValue(lang, out var labels))
            return labels;

        if (LabelsByLanguage.TryGetValue("th", out var thai))
            return thai;

        return LabelsByLanguage.Values.FirstOrDefault()
            ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }
}
