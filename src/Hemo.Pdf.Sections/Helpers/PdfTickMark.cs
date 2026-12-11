using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Sections.Helpers;

/// <summary>
/// Vector tick for cells whose whole value is a check mark (✓ ✔ √ ☑).
/// Sarabun (the only bundled font) has no U+2713 glyph, so on the Linux container
/// (no system symbol fonts) the text rendered as an empty square (tofu) —
/// QA HEM-1074 #3, Medication Record daily columns. Drawing the tick as SVG is font independent.
/// </summary>
public static class PdfTickMark
{
    public const float DefaultSizePt = 7f;

    // Same stroke as the tick inside assets/icons/checkbox-checked.svg (15x15 viewBox), no box.
    public const string TickSvg =
        """
        <svg width="15" height="15" viewBox="0 0 15 15" fill="none" xmlns="http://www.w3.org/2000/svg">
        <path d="M2.5 8.2L5.6 12.2C7 9.1 9 5.8 12.6 2.8" stroke="#1F2933" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"/>
        </svg>
        """;

    private static readonly HashSet<string> TickValues = new(StringComparer.Ordinal)
    {
        "✓", "✔", "√", "☑", "🗸",
    };

    /// <summary>True when the trimmed value is only a tick character.</summary>
    public static bool IsTick(string? value) =>
        !string.IsNullOrWhiteSpace(value) && TickValues.Contains(value.Trim());

    /// <summary>
    /// Inline vector tick inside a text run, sized to the font (replaces the ✓ glyph in
    /// "[✓]" / "(✓)" option marks — same tofu problem on Linux).
    /// </summary>
    public static void Inline(TextDescriptor text, float fontSizePt)
    {
        var size = Math.Max(4f, fontSizePt * 0.8f);
        text.Element(TextInjectedElementAlignment.AboveBaseline)
            .Width(size)
            .Height(size)
            .Svg(TickSvg)
            .FitArea();
    }

    /// <summary>
    /// Writes an option mark: <paramref name="open"/> + tick (vector) or blank + <paramref name="close"/>,
    /// e.g. "[✓]" / "[ ]" or "(✓)" / "( )", without needing a font that has U+2713.
    /// </summary>
    public static void InlineMark(TextDescriptor text, bool on, char open, char close, float fontSizePt, TextStyle? style = null)
    {
        var o = text.Span(open.ToString());
        if (style is not null)
            o.Style(style);
        if (on)
        {
            Inline(text, fontSizePt);
        }
        else
        {
            // Same width as the tick so checked / unchecked marks line up.
            var size = Math.Max(4f, fontSizePt * 0.8f);
            text.Element(TextInjectedElementAlignment.AboveBaseline).Width(size).Height(size);
        }

        var c = text.Span(close.ToString());
        if (style is not null)
            c.Style(style);
    }

    public static void Render(IContainer container, float sizePt = DefaultSizePt)
    {
        container
            .AlignCenter()
            .AlignMiddle()
            .Width(sizePt)
            .Height(sizePt)
            .Svg(TickSvg)
            .FitArea();
    }
}