using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Core.Rendering;
using Hemo.Pdf.Rendering;
using Hemo.Pdf.Sections;
using Hemo.Pdf.Sections.ThaiUr;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using System.Text.Json;

namespace Hemo.Pdf.Layouts.Header;

/// <summary>
/// Word-lite multi-paragraph block for designer <c>narrative</c>.
/// Phase 4.6: the designer box has a fixed height; paragraphs past its bottom used to vanish
/// silently (QuestPDF drops content that cannot page out of a layer). Paragraph heights are
/// estimated from Sarabun advance widths; the paragraph crossing the bottom is clamped with
/// "…" and the rest are reported as hidden. Narratives that fit are drawn exactly as before.
/// </summary>
public static class ConfigurableNarrativeComposer
{
    private const Unit Mm = Unit.Millimetre;
    private const float DefaultParagraphSpacingMm = 3.5f;
    private const float SubIndentMm = 6f;

    public static void Compose(
        IContainer container,
        HprpDesignerElement element,
        JsonElement? data)
    {
        var paragraphs = HprpNarrativeParagraphs.Resolve(element, data);
        var chrome = element.Chrome;
        var bw = string.IsNullOrWhiteSpace(chrome?.Border)
            ? 0f
            : HprpChrome.ResolveBorderWidth(chrome);
        var fill = HprpChrome.FileHeaderFillOrNull(chrome);
        var fontSize = chrome?.FontSize is > 0 and < 48
            ? chrome.FontSize.Value
            : 11f;
        var spacing = chrome?.RowHeightMm is > 0
            ? chrome.RowHeightMm.Value
            : DefaultParagraphSpacingMm;

        var box = container;
        if (bw > 0)
            box = box.Border(bw);
        if (!string.IsNullOrWhiteSpace(fill))
            box = box.Background(fill!);

        box = box
            .Padding(NarrativeLayout.FramePaddingMm * 0.55f, Mm)
            .AlignTop();

        if (paragraphs.Count == 0)
        {
            box.Text("(empty narrative)").FontSize(8).FontColor("#888888");
            return;
        }

        var caps = BudgetLines(element, paragraphs, fontSize, spacing, bw);
        box.Column(col =>
        {
            col.Spacing(spacing, Mm);
            for (var i = 0; i < paragraphs.Count && caps[i] != 0; i++)
            {
                var para = paragraphs[i];
                var cap = caps[i];
                col.Item().Element(c => DrawParagraph(c, para, fontSize, cap));
            }
        });
    }

    /// <summary>Per paragraph: -1 = draw unclamped, n &gt; 0 = clamp to n lines, 0 = hidden.</summary>
    private static int[] BudgetLines(HprpDesignerElement element, IReadOnlyList<HprpNarrativeParagraph> paragraphs, float fontSize, float spacingMm, float borderPt)
    {
        var caps = Enumerable.Repeat(-1, paragraphs.Count).ToArray();
        var b = element.Box;
        if (b is null || b.HMm <= 1f || b.WMm <= 1f)
            return caps;

        const float ptPerMm = 72f / 25.4f;
        var padMm = NarrativeLayout.FramePaddingMm * 0.55f;
        var remaining = (b.HMm - 2 * padMm) * ptPerMm - 2 * borderPt;
        var spacingPt = spacingMm * ptPerMm;
        var id = string.IsNullOrWhiteSpace(element.Id) ? "narrative" : element.Id!;
        var first = (element.Chrome?.ParagraphFrom ?? 0) + 1;

        for (var i = 0; i < paragraphs.Count; i++)
        {
            var para = paragraphs[i];
            var size = ParagraphSize(para, fontSize);
            var pitch = size * NarrativeLayout.LineHeight;
            var widthPt = (b.WMm - 2 * padMm - (para.Sub ? SubIndentMm : 0f)) * ptPerMm - 2 * borderPt;
            var text = para.Text ?? "";
            var lines = string.IsNullOrWhiteSpace(text) ? 1 : TextWidthEstimator.EstimateLines(text, widthPt, size, IsTitle(para));
            var gap = i > 0 ? spacingPt : 0f;
            var need = gap + lines * pitch;
            if (need <= remaining + 0.5f)
            {
                remaining -= need;
                continue;
            }

            var fit = (int)Math.Floor((remaining - gap + 0.5f) / pitch);
            var hiddenFrom = i;
            if (fit >= 1 && text.IndexOf('\n') < 0)
            {
                caps[i] = fit;
                RenderWarnings.Report(RenderWarnings.KindTextClamped, new RenderSite(id, "paragraph", (first + i).ToString()), text);
                hiddenFrom = i + 1;
            }

            for (var j = hiddenFrom; j < paragraphs.Count; j++)
                caps[j] = 0;
            if (hiddenFrom < paragraphs.Count)
            {
                var label = hiddenFrom == paragraphs.Count - 1
                    ? (first + hiddenFrom).ToString()
                    : $"{first + hiddenFrom}-{first + paragraphs.Count - 1}";
                RenderWarnings.Report(RenderWarnings.KindRowsHidden, new RenderSite(id, "paragraph", label), paragraphs[hiddenFrom].Text ?? "");
            }

            break;
        }

        return caps;
    }

    private static bool IsTitle(HprpNarrativeParagraph para) =>
        string.Equals((para.Role ?? "body").Trim(), "title", StringComparison.OrdinalIgnoreCase);

    private static float ParagraphSize(HprpNarrativeParagraph para, float fontSize) =>
        (para.Role ?? "body").Trim().ToLowerInvariant() switch
        {
            "title" => Math.Max(fontSize, 13f),
            "note" => Math.Max(8f, fontSize - 1.5f),
            _ => fontSize,
        };

    private static void DrawParagraph(IContainer container, HprpNarrativeParagraph para, float fontSize, int cap = -1)
    {
        var role = (para.Role ?? "body").Trim().ToLowerInvariant();
        var align = (para.Align ?? (role == "title" ? "center" : "left")).Trim().ToLowerInvariant();
        var size = role switch
        {
            "title" => Math.Max(fontSize, 13f),
            "note" => Math.Max(8f, fontSize - 1.5f),
            _ => fontSize,
        };

        var text = para.Text ?? "";
        if (string.IsNullOrWhiteSpace(text))
            text = "\u00A0";

        IContainer box = container;
        if (para.Sub)
            box = box.PaddingLeft(SubIndentMm, Mm);

        box = align switch
        {
            "center" => box.AlignCenter(),
            "right" => box.AlignRight(),
            _ => box.AlignLeft(),
        };

        var style = role is "title"
            ? ThaiUrText.Bold.FontSize(size).LineHeight(NarrativeLayout.LineHeight)
            : ThaiUrText.Base.FontSize(size).LineHeight(NarrativeLayout.LineHeight);

        // Soft line breaks: split on \n so Studio/Word-like multi-line paragraphs work.
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (lines.Length == 1)
        {
            if (cap > 0)
            {
                var t0 = lines[0];
                box.Text(t =>
                {
                    t.DefaultTextStyle(style);
                    t.ClampLines(cap, "…");
                    t.Span(t0);
                });
                return;
            }

            box.Text(lines[0]).Style(style);
            return;
        }

        box.Column(col =>
        {
            col.Spacing(1f, Mm);
            foreach (var line in lines)
            {
                col.Item().Text(string.IsNullOrEmpty(line) ? "\u00A0" : line).Style(style);
            }
        });
    }
}
