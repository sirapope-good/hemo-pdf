using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Core.Rendering;
using Hemo.Pdf.Sections.Helpers;
using Hemo.Pdf.Sections.ThaiUr;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using System.Linq;
using System.Text.Json;

namespace Hemo.Pdf.Layouts.Header;

/// <summary>
/// Designer <c>field-row</c>: checkbox option lists + fill-in text for paper-like forms.
/// Empty bind → unchecked / blank underline (printable blank report).
/// </summary>
public static class ConfigurableFieldRowComposer
{
    private const Unit Mm = Unit.Millimetre;
    // Width estimate only (fit/clamp); the tick itself is drawn as a vector (PdfTickMark.InlineMark).
    private const string CheckedMark = "[✓]";

    public static void Compose(
        IContainer container,
        HprpDesignerElement element,
        JsonElement? data)
    {
        var chrome = element.Chrome;
        var bw = string.IsNullOrWhiteSpace(chrome?.Border)
            ? 0f
            : HprpChrome.ResolveBorderWidth(chrome);
        var split = HprpChrome.ResolveSegmentBorderWidth(chrome);
        var fill = HprpChrome.FileHeaderFillOrNull(chrome) ?? Colors.White;

        var box = container
            .Border(bw)
            .Background(fill)
            .Height(Math.Max(3f, element.Box.HMm), Mm);
        if (split <= 0)
            box = box.PaddingHorizontal(2f);
        box = box.AlignMiddle();

        var fontSize = chrome?.FontSize is > 0 and < 48 ? chrome.FontSize.Value : 8f;
        var labelStyle = ThaiUrText.Base.FontSize(fontSize);
        var valueStyle = ThaiUrText.Bold.FontSize(fontSize);

        var segments = element.Segments;
        if (segments is not { Count: > 0 })
        {
            box.Text("\u00A0").Style(labelStyle);
            return;
        }

        // Phase 4.6: fixed-height slot -> clamp to the lines that fit (no-op when it fits) and report.
        const float ptPerMm = 72f / 25.4f;
        var id = string.IsNullOrWhiteSpace(element.Id) ? "field-row" : element.Id!;
        var innerHMm = Math.Max(3f, element.Box.HMm) - 2 * bw / ptPerMm;
        var innerWMm = element.Box.WMm - 2 * bw / ptPerMm - (split <= 0 ? 4f / ptPerMm : 0f);
        var flexSum = segments.Sum(s => s.Flex is > 0 ? s.Flex.Value : 1f);

        box.Row(row =>
        {
            for (var i = 0; i < segments.Count; i++)
            {
                var segment = segments[i];
                var flex = segment.Flex is > 0 ? segment.Flex.Value : 1f;
                var slot = FitSlot.FromMm(innerHMm, fontSize, innerWMm * flex / flexSum - (split > 0 ? 2.4f : 0f), lineHeight: 1f, bold: true);
                var site = new RenderSite(id, string.IsNullOrWhiteSpace(segment.Label) ? $"segment{i + 1}" : segment.Label!.Trim());
                IContainer cell = row.RelativeItem(flex);
                if (split > 0 && i < segments.Count - 1)
                    cell = cell.BorderRight(split);
                if (split > 0)
                    cell = cell.PaddingHorizontal(1.2f, Mm);
                cell = cell.AlignMiddle();
                cell = AlignContainer(cell, segment.Align ?? "left");
                var kind = (segment.Kind ?? HprpFieldRowSegmentKinds.Text).Trim().ToLowerInvariant();
                if (kind == HprpFieldRowSegmentKinds.Options)
                    ComposeOptions(cell, segment, data, labelStyle, valueStyle, slot, site, fontSize);
                else
                    ComposeText(cell, segment, data, labelStyle, valueStyle, slot, site);
            }
        });
    }

    private static void ComposeOptions(
        IContainer cell,
        HprpFieldRowSegment segment,
        JsonElement? data,
        TextStyle labelStyle,
        TextStyle valueStyle,
        FitSlot slot,
        RenderSite site,
        float fontSize)
    {
        var bound = ResolveBound(segment.Bind, data);
        var options = segment.Options ?? Array.Empty<HprpFieldOption>();
        if (options.Count == 0)
        {
            cell.Text(string.IsNullOrWhiteSpace(segment.Label) ? "\u00A0" : segment.Label).Style(labelStyle);
            return;
        }

        if (segment.Wrap)
        {
            var perLine = segment.OptionsPerLine is > 0 ? segment.OptionsPerLine.Value : 4;
            cell.Column(col =>
            {
                if (!string.IsNullOrWhiteSpace(segment.Label))
                {
                    col.Item().Text(t =>
                    {
                        t.Span(segment.Label!.TrimEnd() + " ").Style(labelStyle);
                    });
                }

                for (var i = 0; i < options.Count; i += perLine)
                {
                    var chunk = options.Skip(i).Take(perLine).ToList();
                    col.Item().Text(t => WriteOptions(t, chunk, bound, labelStyle, valueStyle, leadingLabel: null, fontSize));
                }
            });
            return;
        }

        var plain = (string.IsNullOrWhiteSpace(segment.Label) ? "" : segment.Label!.TrimEnd() + " ")
            + string.Join("  ", options.Select(o => $"{CheckedMark} {HprpFieldRowMatching.DisplayLabel(o)}"));
        var cap = PdfFitText.LineCap(plain, slot, site);
        cell.Text(t =>
        {
            if (cap > 0)
                t.ClampLines(cap, "…");
            WriteOptions(t, options, bound, labelStyle, valueStyle, segment.Label, fontSize);
        });
    }

    private static void WriteOptions(
        TextDescriptor t,
        IReadOnlyList<HprpFieldOption> options,
        string? bound,
        TextStyle labelStyle,
        TextStyle valueStyle,
        string? leadingLabel,
        float fontSizePt)
    {
        if (!string.IsNullOrWhiteSpace(leadingLabel))
            t.Span(leadingLabel!.TrimEnd() + " ").Style(labelStyle);

        for (var i = 0; i < options.Count; i++)
        {
            var opt = options[i];
            var on = HprpFieldRowMatching.IsSelected(bound, opt);
            // Vector tick: Sarabun has no U+2713, "[✓]" printed as a tofu square on Linux.
            var style = on ? valueStyle : labelStyle;
            PdfTickMark.InlineMark(t, on, '[', ']', fontSizePt, style);
            t.Span($" {HprpFieldRowMatching.DisplayLabel(opt)}").Style(style);
            if (i < options.Count - 1)
                t.Span("  ").Style(labelStyle);
        }
    }

    private static void ComposeText(
        IContainer cell,
        HprpFieldRowSegment segment,
        JsonElement? data,
        TextStyle labelStyle,
        TextStyle valueStyle,
        FitSlot slot,
        RenderSite site)
    {
        var value = Hemo.Pdf.Core.Hprp.HprpBindFormat.Apply(ResolveBound(segment.Bind, data), segment.Format);
        if (string.IsNullOrWhiteSpace(value) && !string.IsNullOrWhiteSpace(segment.Text))
            value = segment.Text!.Trim();

        var cap = string.IsNullOrWhiteSpace(value)
            ? 0
            : PdfFitText.LineCap((string.IsNullOrWhiteSpace(segment.Label) ? "" : segment.Label!.TrimEnd() + " ") + value, slot, site);
        cell.Text(t =>
        {
            if (cap > 0)
                t.ClampLines(cap, "…");
            if (!string.IsNullOrWhiteSpace(segment.Label))
                t.Span(segment.Label!.TrimEnd() + " ").Style(labelStyle);

            if (!string.IsNullOrWhiteSpace(value))
            {
                t.Span(value).Style(valueStyle);
                return;
            }

            if (segment.BlankLine)
                t.Span("........................").Style(labelStyle);
            else
                t.Span("\u00A0").Style(labelStyle);
        });
    }

    private static string? ResolveBound(string? bind, JsonElement? data)
    {
        if (string.IsNullOrWhiteSpace(bind) || data is not JsonElement root || root.ValueKind != JsonValueKind.Object)
            return null;
        var path = bind.Trim();
        if (!path.StartsWith("$", StringComparison.Ordinal))
            path = "$." + path.TrimStart('.');
        return Hemo.Pdf.Core.Hprp.HprpJsonPath.AsString(Hemo.Pdf.Core.Hprp.HprpJsonPath.Select(root, path));
    }

    private static IContainer AlignContainer(IContainer box, string align) =>
        align.Trim().ToLowerInvariant() switch
        {
            "left" => box.AlignLeft(),
            "right" => box.AlignRight(),
            _ => box.AlignCenter(),
        };
}
