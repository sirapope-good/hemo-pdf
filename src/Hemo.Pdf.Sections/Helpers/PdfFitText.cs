using Hemo.Pdf.Core.Rendering;
using Hemo.Pdf.Rendering;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Sections.Helpers;

public enum FitTextAlign
{
    Left,
    Center,
    Right,
}

/// <summary>
/// Geometry of a fixed-height text slot. QuestPDF's Sarabun line height is exactly
/// <c>fontSize × 1.3</c> (or <c>fontSize × LineHeight</c> when the style sets one).
/// </summary>
public readonly record struct FitSlot(
    float HeightPt,
    float FontSizePt,
    float? WidthPt = null,
    float LineHeight = FitSlot.NaturalLineHeight,
    bool Bold = false)
{
    public const float NaturalLineHeight = 1.3f;
    private const float PtPerMm = 72f / 25.4f;

    public static FitSlot FromMm(float heightMm, float fontSizePt, float? widthMm = null, float lineHeight = NaturalLineHeight, bool bold = false) =>
        new(heightMm * PtPerMm, fontSizePt, widthMm is > 0 ? widthMm.Value * PtPerMm : null, lineHeight, bold);

    /// <summary>Whole lines that fit the slot height.</summary>
    public int LinesThatFit => Math.Max(0, (int)Math.Floor((HeightPt + 0.05f) / Math.Max(0.1f, FontSizePt * LineHeight)));
}

/// <summary>
/// Overflow-safe text for fixed-height slots (grid cells, header fields, table slots).
/// Without it, a child taller than its fixed <c>.Height(...)</c> makes QuestPDF drop the
/// rest of the column silently (rows/fields vanish) or throw a layout exception.
/// The text is always clamped to the lines that fit the slot (<c>ClampLines</c> is a no-op
/// when it already fits, so non-overflowing output is unchanged). Whether a clamp actually
/// happened is estimated from Sarabun advance widths when the slot width is known, and
/// reported to <see cref="RenderWarnings"/>.
/// This is deliberately static: QuestPDF 2024.7 dynamic components re-compose on every
/// measure pass and the elements they create are never released (≈130 KB per cell per render).
/// </summary>
public static class PdfFitText
{
    public static void FitText(
        this IContainer container,
        string? text,
        TextStyle style,
        FitSlot slot,
        RenderSite? site,
        int maxLines = 0,
        FitTextAlign align = FitTextAlign.Left)
    {
        var value = text ?? "";
        var fit = slot.LinesThatFit;
        var cap = maxLines > 0 ? Math.Min(maxLines, fit) : fit;

        if (string.IsNullOrWhiteSpace(value))
        {
            Draw(container, value, style, 0, align);
            return;
        }

        if (cap <= 0)
        {
            // Slot is shorter than one line: shrink a single clamped line instead of overflowing.
            Report(site, value);
            container.ScaleToFit().Element(c => Draw(c, value, style, 1, align));
            return;
        }

        if (slot.WidthPt is > 0 && site is not null)
        {
            var estimated = TextWidthEstimator.EstimateLines(value, slot.WidthPt.Value, slot.FontSizePt, slot.Bold);
            if (estimated > cap)
                Report(site, value);
        }

        Draw(container, value, style, cap, align);
    }

    /// <summary>
    /// For callers composing their own <c>TextDescriptor</c> (mixed spans): the line cap for the slot
    /// (0 = not even one line fits), reporting a clamp when the estimate says the text is longer.
    /// </summary>
    public static int LineCap(string? text, FitSlot slot, RenderSite? site, int maxLines = 0)
    {
        var fit = slot.LinesThatFit;
        var cap = maxLines > 0 ? Math.Min(maxLines, fit) : fit;
        if (string.IsNullOrWhiteSpace(text) || site is null)
            return cap;
        if (cap <= 0
            || slot.WidthPt is > 0 && TextWidthEstimator.EstimateLines(text, slot.WidthPt.Value, slot.FontSizePt, slot.Bold) > cap)
            Report(site, text!);
        return cap;
    }

    private static void Draw(IContainer c, string text, TextStyle style, int lines, FitTextAlign align)
    {
        c.Text(t =>
        {
            t.DefaultTextStyle(style);
            if (align == FitTextAlign.Center)
                t.AlignCenter();
            else if (align == FitTextAlign.Right)
                t.AlignRight();
            if (lines > 0)
                t.ClampLines(lines, "…");
            t.Span(text);
        });
    }

    private static void Report(RenderSite? site, string text)
    {
        if (site is not null)
            RenderWarnings.Report(RenderWarnings.KindTextClamped, site, text);
    }
}
