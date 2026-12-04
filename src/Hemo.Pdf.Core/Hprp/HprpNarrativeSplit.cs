using System.Text.Json;
using Hemo.Pdf.Core.Hprp.Table;

namespace Hemo.Pdf.Core.Hprp;

/// <summary>
/// Phase 5: page-flowing designer <c>narrative</c> (<c>chrome.flowParagraphs: true</c>).
/// Fits as many whole paragraphs as the remaining page height allows and hands the rest
/// to a continuation element (same id, <c>paragraphFrom</c> moved on) for the next page,
/// the same way <see cref="HprpDesignerDataGridSplit"/> pages data-grid rows.
/// Heights mirror <c>ConfigurableNarrativeComposer</c> (padding, line height, sub indent,
/// role font sizes) so the composer never has to clamp a flowed box.
/// </summary>
public static class HprpNarrativeSplit
{
    /// <summary>
    /// Wrapped line counter (text, width pt, font size pt, bold). The rendering layer plugs in the
    /// Sarabun advance-width estimator; the fallback below is deliberately pessimistic.
    /// </summary>
    public static Func<string, float, float, bool, int>? LineCounter { get; set; }

    // Keep in sync with ConfigurableNarrativeComposer / NarrativeLayout (Sections).
    public const float FramePaddingMm = 7f * 0.55f;
    public const float LineHeight = 1.55f;
    public const float SubIndentMm = 6f;
    public const float DefaultParagraphSpacingMm = 3.5f;
    public const float SoftBreakSpacingMm = 1f;

    /// <summary>Extra height per flowed box so estimator rounding can never push the last line out.</summary>
    public const float SafetyMm = 1.5f;

    private const float PtPerMm = 72f / 25.4f;
    private const float MinH = 3f;

    public static bool IsFlowing(HprpDesignerElement element) =>
        string.Equals(element.Type, HprpDesignerElementTypes.Narrative, StringComparison.OrdinalIgnoreCase)
        && element.Chrome?.FlowParagraphs == true;

    /// <summary>
    /// Fit the narrative into <paramref name="remainingMm"/>.
    /// Everything fits: one element, height = max(box.hMm, content).
    /// Otherwise: fitted window (height = remainingMm) + leftover window (natural height).
    /// When not even the first paragraph fits, returns the whole element at its natural height and
    /// no leftover so the caller moves it to the next page; on an already empty page the first
    /// paragraph takes the page (clamped + reported by the composer) and the rest continue.
    /// </summary>
    public static (HprpDesignerElement Fitted, HprpDesignerElement? Leftover) Fit(
        HprpDesignerElement element,
        JsonElement? data,
        float remainingMm,
        float widthMm,
        bool pageEmpty = false)
    {
        if (!IsFlowing(element))
            return (element, null);

        var paragraphs = HprpNarrativeParagraphs.Resolve(element, data);
        var heights = MeasureParagraphs(element, paragraphs, widthMm);
        var spacing = Spacing(element);
        var minH = element.Box.HMm > 0 ? element.Box.HMm : MinH;
        var natural = NaturalHeight(heights, spacing);

        if (natural <= remainingMm + 0.01f)
            return (WithHeight(element, Math.Min(Math.Max(minH, natural), Math.Max(natural, remainingMm))), null);

        // Greedy whole-paragraph fit.
        var used = 2 * FramePaddingMm + SafetyMm;
        var k = 0;
        for (; k < heights.Count; k++)
        {
            var need = heights[k] + (k > 0 ? spacing : 0f);
            if (used + need > remainingMm + 0.01f)
                break;
            used += need;
        }

        if (k == 0)
        {
            // Not even one paragraph: next page, unless this page is already empty
            // (a single paragraph taller than a page is clamped + reported by the composer).
            if (!pageEmpty || remainingMm >= float.MaxValue / 2)
                return (WithHeight(element, natural), null);
            k = 1;
        }

        if (k >= paragraphs.Count)
            return (WithHeight(element, remainingMm), null);

        var from = Math.Max(0, element.Chrome?.ParagraphFrom ?? 0);
        var count = element.Chrome?.ParagraphCount;
        var chrome = element.Chrome!;

        var fitted = element
            .WithChrome(chrome.WithParagraphWindow(from, k))
            .WithBox(Box(element, remainingMm));

        var restHeights = heights.Skip(k).ToList();
        var leftover = element
            .WithChrome(chrome.WithParagraphWindow(from + k, count is >= 0 ? Math.Max(0, count.Value - k) : null))
            .WithBox(Box(element, Math.Max(MinH, NaturalHeight(restHeights, spacing))));
        return (fitted, leftover);
    }

    /// <summary>Content height incl. frame padding and safety margin.</summary>
    public static float NaturalHeight(IReadOnlyList<float> paragraphHeights, float spacingMm)
    {
        if (paragraphHeights.Count == 0)
            return MinH;
        var h = 2 * FramePaddingMm + SafetyMm;
        for (var i = 0; i < paragraphHeights.Count; i++)
            h += paragraphHeights[i] + (i > 0 ? spacingMm : 0f);
        return h;
    }

    public static List<float> MeasureParagraphs(
        HprpDesignerElement element,
        IReadOnlyList<HprpNarrativeParagraph> paragraphs,
        float widthMm)
    {
        var fontSize = element.Chrome?.FontSize is > 0 and < 48 ? element.Chrome.FontSize.Value : 11f;
        var border = string.IsNullOrWhiteSpace(element.Chrome?.Border) ? 0f : HprpChrome.ResolveBorderWidth(element.Chrome);
        var list = new List<float>(paragraphs.Count);
        foreach (var p in paragraphs)
        {
            var role = (p.Role ?? "body").Trim().ToLowerInvariant();
            var size = role switch
            {
                "title" => Math.Max(fontSize, 13f),
                "note" => Math.Max(8f, fontSize - 1.5f),
                _ => fontSize,
            };
            var widthPt = (widthMm - 2 * FramePaddingMm - (p.Sub ? SubIndentMm : 0f)) * PtPerMm - 2 * border;
            var text = (p.Text ?? "").Replace("\r\n", "\n");
            var softBreaks = text.Count(c => c == '\n');
            var lines = string.IsNullOrWhiteSpace(text) ? 1 : CountLines(text, widthPt, size, role == "title");
            list.Add(lines * size * LineHeight / PtPerMm + softBreaks * SoftBreakSpacingMm);
        }

        return list;
    }

    private static int CountLines(string text, float widthPt, float size, bool bold)
    {
        if (LineCounter is { } counter)
            return Math.Max(1, counter(text, widthPt, size, bold));

        // Fallback: 0.6 em per character, hard breaks honoured.
        var perLine = Math.Max(1, (int)Math.Floor(widthPt / (size * 0.6f)));
        return text.Split('\n').Sum(l => Math.Max(1, (int)Math.Ceiling(l.Length / (double)perLine)));
    }

    private static float Spacing(HprpDesignerElement element) =>
        element.Chrome?.RowHeightMm is > 0 ? element.Chrome.RowHeightMm.Value : DefaultParagraphSpacingMm;

    private static HprpDesignerElement WithHeight(HprpDesignerElement element, float h) =>
        element.WithBox(Box(element, h));

    private static HprpDesignerBox Box(HprpDesignerElement element, float h) => new()
    {
        XMm = element.Box.XMm,
        YMm = element.Box.YMm,
        WMm = element.Box.WMm,
        HMm = h,
    };
}
