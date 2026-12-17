using System.Text.Json.Serialization;

namespace Hemo.Pdf.Core.Hprp.Table;

/// <summary>One selectable choice inside a <c>field-row</c> options segment.</summary>
public sealed class HprpFieldOption
{
    /// <summary>Canonical value stored / compared (e.g. <c>ชาย</c> or <c>M</c>).</summary>
    [JsonPropertyName("value")]
    public string Value { get; init; } = "";

    /// <summary>Printed label next to the checkbox (defaults to <see cref="Value"/>).</summary>
    [JsonPropertyName("label")]
    public string? Label { get; init; }

    /// <summary>Extra strings that also select this option (e.g. <c>M</c>, <c>Male</c>).</summary>
    [JsonPropertyName("match")]
    public IReadOnlyList<string>? Match { get; init; }
}

/// <summary>
/// One horizontal segment in a <c>field-row</c>:
/// <c>options</c> (checkbox list) or <c>text</c> (label + bound value / blank line).
/// </summary>
public sealed class HprpFieldRowSegment
{
    /// <summary><c>options</c> | <c>text</c> (default <c>text</c>).</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = HprpFieldRowSegmentKinds.Text;

    [JsonPropertyName("label")]
    public string? Label { get; init; }

    /// <summary>JSON path for selected value / fill-in text.</summary>
    [JsonPropertyName("bind")]
    public string? Bind { get; init; }

    /// <summary>Optional display format for the fill-in text (text kind), e.g. <c>date:be</c> — see <see cref="Hemo.Pdf.Core.Hprp.HprpBindFormat"/>.</summary>
    [JsonPropertyName("format")]
    public string? Format { get; init; }

    /// <summary>Hardcoded text when bind is empty (text kind only).</summary>
    [JsonPropertyName("text")]
    public string? Text { get; init; }

    [JsonPropertyName("options")]
    public IReadOnlyList<HprpFieldOption>? Options { get; init; }

    /// <summary>Relative width weight (default 1).</summary>
    [JsonPropertyName("flex")]
    public float? Flex { get; init; }

    /// <summary><c>left</c> / <c>center</c> / <c>right</c>.</summary>
    [JsonPropertyName("align")]
    public string? Align { get; init; }

    /// <summary>
    /// When true and the bound value is empty, draw a dotted underline for handwriting
    /// (blank-form printing).
    /// </summary>
    [JsonPropertyName("blankLine")]
    public bool BlankLine { get; init; } = true;

    /// <summary>Wrap checkbox options onto additional lines (options kind).</summary>
    [JsonPropertyName("wrap")]
    public bool Wrap { get; init; }

    /// <summary>Max options per line when <see cref="Wrap"/> is true (default 4).</summary>
    [JsonPropertyName("optionsPerLine")]
    public int? OptionsPerLine { get; init; }

    /// <summary>
    /// qe11 Phase 2: fixed segment width in mm (ThaiUR label / value columns). Segments without it share
    /// the remaining width by <see cref="Flex"/>.
    /// </summary>
    [JsonPropertyName("widthMm")]
    public float? WidthMm { get; init; }

    /// <summary>
    /// qe11 Phase 2: text segment — print the bound value in regular weight (ThaiUR values), not bold.
    /// </summary>
    [JsonPropertyName("regular")]
    public bool? Regular { get; init; }

    /// <summary>
    /// qe11 Phase 2: thaiur options — draw the checkbox before the option label
    /// (ThaiUR footer check lists, <c>CheckLine</c>) instead of letter-then-checkbox (Y/N cells).
    /// </summary>
    [JsonPropertyName("checkboxFirst")]
    public bool? CheckboxFirst { get; init; }

    /// <summary>
    /// qe11: left indent of this segment's content in points (ThaiUR: 1 pt on form rows, 1.5 pt in the
    /// header meta / Date cells). Unset = the row default (chrome.padLeftPt, else 0 for thaiur style).
    /// </summary>
    [JsonPropertyName("padLeftPt")]
    public float? PadLeftPt { get; init; }

    /// <summary>qe11: right inset (pt) inside this segment's cell; shrinks the text slot (used for clamp width).</summary>
    [JsonPropertyName("padRightPt")]
    public float? PadRightPt { get; init; }

    /// <summary>qe11: font size (pt) of this segment's text, e.g. ThaiUR vital units at 5.5 pt. Unset = row font size.</summary>
    [JsonPropertyName("fontSize")]
    public float? FontSize { get; init; }

    /// <summary>
    /// qe11: checkboxFirst options — checkbox size in pt (default 6.5, ThaiUR footer CheckLine; the
    /// prescription checkboxes are the 8 pt default).
    /// </summary>
    [JsonPropertyName("checkboxSizePt")]
    public float? CheckboxSizePt { get; init; }

    /// <summary>qe11: checkboxFirst options — gap in pt between the checkbox and its label (default 2).</summary>
    [JsonPropertyName("checkboxGapPt")]
    public float? CheckboxGapPt { get; init; }

    /// <summary>qe11: checkboxFirst options — width in mm reserved for the option label (ThaiUR "HD" is 12 mm).</summary>
    [JsonPropertyName("optionLabelWidthMm")]
    public float? OptionLabelWidthMm { get; init; }

    /// <summary>qe11: options — gap in pt before each option after the first (default 1.5 mm).</summary>
    [JsonPropertyName("optionGapPt")]
    public float? OptionGapPt { get; init; }

    /// <summary>qe11: options — gap in pt between an option label and the next option's checkbox (overrides optionGapPt).</summary>
    [JsonPropertyName("optionTrailGapPt")]
    public float? OptionTrailGapPt { get; init; }

    /// <summary>
    /// qe11: options — draw the label first and push the checkbox to the right edge of the segment
    /// (ThaiUR AVF/AVG post checks).
    /// </summary>
    [JsonPropertyName("checkboxEnd")]
    public bool? CheckboxEnd { get; init; }

    /// <summary>
    /// qe11: bold text for this segment. Unset keeps the default (ThaiUR: labels are regular except where the
    /// C# form bolds them — header meta / Diagnosis labels, footer strip labels).
    /// </summary>
    [JsonPropertyName("bold")]
    public bool? Bold { get; init; }

    /// <summary>
    /// qe11: draw a vertical rule on the left edge of this segment (full row height), e.g. between the
    /// Diagnosis / Drug Allergy / Date / HD NO. cells of the ThaiUR header row. Does not move the text.
    /// </summary>
    [JsonPropertyName("dividerBefore")]
    public bool? DividerBefore { get; init; }

    /// <summary>
    /// qe11: text — lay the label out as its own auto-width item and the value in the remaining width
    /// (QuestPDF Row AutoItem + RelativeItem, as the ThaiUR Post Vital cells do). A trailing space after the
    /// label then takes no width, unlike "label value" in one text run. Unset keeps the single text run.
    /// </summary>
    [JsonPropertyName("labelAuto")]
    public bool? LabelAuto { get; init; }

    /// <summary>qe11: text printed when the bound value is empty, e.g. "-" (ThaiUR Diagnosis / Drug Allergy).</summary>
    [JsonPropertyName("emptyText")]
    public string? EmptyText { get; init; }

    /// <summary>
    /// HEM-1074 Phase 3: text printed before the resolved value (e.g. "BP "). Applied only when the value is
    /// non-empty — never to an empty value or to emptyText.
    /// </summary>
    [JsonPropertyName("prefix")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Prefix { get; init; }

    /// <summary>
    /// HEM-1074 Phase 3: text printed after the resolved value (e.g. " Kg", " ml"). Applied only when the value is
    /// non-empty — a blank bind never prints a dangling unit, and emptyText ("-") never gets it.
    /// </summary>
    [JsonPropertyName("suffix")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Suffix { get; init; }

    /// <summary>
    /// HEM-1074 (G): spaces printed after the label in the label's own style (default 1). The Default form
    /// prints "Pre HD  " — two bold spaces — before the vitals text.
    /// </summary>
    [JsonPropertyName("labelSpaces")]
    public int? LabelSpaces { get; init; }

    /// <summary>The label followed by its <see cref="LabelSpaces"/> (1 when unset, 0–8).</summary>
    public string LabelWithGap() =>
        (Label ?? "").TrimEnd() + new string(' ', Math.Clamp(LabelSpaces ?? 1, 0, 8));
}

public static class HprpFieldRowSegmentKinds
{
    public const string Options = "options";
    public const string Text = "text";
}

/// <summary>Pure matching helpers for field-row checkbox selection.</summary>
public static class HprpFieldRowMatching
{
    public static bool IsSelected(string? boundValue, HprpFieldOption option)
    {
        if (option is null || string.IsNullOrWhiteSpace(boundValue))
            return false;

        var raw = boundValue.Trim();
        if (ValuesEqual(raw, option.Value))
            return true;

        if (!string.IsNullOrWhiteSpace(option.Label) && ValuesEqual(raw, option.Label))
            return true;

        if (option.Match is { Count: > 0 })
        {
            foreach (var alias in option.Match)
            {
                if (ValuesEqual(raw, alias))
                    return true;
            }
        }

        return false;
    }

    public static string DisplayLabel(HprpFieldOption option) =>
        string.IsNullOrWhiteSpace(option.Label) ? (option.Value ?? "") : option.Label!.Trim();

    private static bool ValuesEqual(string a, string? b) =>
        !string.IsNullOrWhiteSpace(b)
        && string.Equals(a, b.Trim(), StringComparison.OrdinalIgnoreCase);
}
