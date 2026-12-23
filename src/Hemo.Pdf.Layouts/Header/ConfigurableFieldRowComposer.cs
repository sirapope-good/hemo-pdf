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
        // qe11: chrome.borderBottom (without other side overrides) — bottom rule drawn as an overlay so
        // the row content does not move (keeps ThaiUR byte-identical).
        var hasOtherSides = HprpChrome.HasNonBottomSideBorderOverrides(element.Chrome);
        var bottom = hasOtherSides ? 0f : RuleWidth(element.Chrome?.BorderBottom, element.Chrome);
        if (bottom <= 0)
        {
            ComposeCore(container, element, data);
            return;
        }

        container.Layers(layers =>
        {
            layers.PrimaryLayer().Element(c => ComposeCore(c, element, data));
            layers.Layer().AlignBottom().ExtendHorizontal().Height(bottom).Background(Colors.Black);
        });
    }

    private static float RuleWidth(string? rule, HprpChrome? chrome)
    {
        var thaiur = HprpChrome.IsThaiUrStyle(chrome);
        return rule?.Trim().ToLowerInvariant() switch
        {
            "thin" => thaiur ? HemosheetThaiUrStyle.BorderWidth : 0.5f,
            "medium" => 1f,
            _ => 0f,
        };
    }

    private static void ComposeCore(
        IContainer container,
        HprpDesignerElement element,
        JsonElement? data)
    {
        var chrome = element.Chrome;
        var thaiur = HprpChrome.IsThaiUrStyle(chrome);
        var bw = string.IsNullOrWhiteSpace(chrome?.Border)
            ? 0f
            : thaiur && chrome!.Border!.Trim().Equals("thin", StringComparison.OrdinalIgnoreCase)
                ? HemosheetThaiUrStyle.BorderWidth
                : HprpChrome.ResolveBorderWidth(chrome);
        var split = HprpChrome.ResolveSegmentBorderWidth(chrome);
        var fill = HprpChrome.FileHeaderFillOrNull(chrome) ?? Colors.White;

        var grow = chrome?.Grow == true;
        var thinW = thaiur ? HemosheetThaiUrStyle.BorderWidth : 0.5f;
        IContainer framed;
        if (HprpChrome.HasNonBottomSideBorderOverrides(chrome))
        {
            var s = HprpChrome.ResolveSideBorderWidths(chrome, bw, thinW);
            framed = container.BorderTop(s.Top).BorderRight(s.Right).BorderBottom(s.Bottom).BorderLeft(s.Left).Background(fill);
        }
        else
        {
            framed = container.Border(bw).Background(fill);
        }
        // HEM-1074 (G): chrome.grow — MinHeight row (C# Default header meta lines): long text wraps and grows the row.
        var box = grow
            ? framed.MinHeight(Math.Max(3f, element.Box.HMm), Mm)
            : framed.Height(Math.Max(3f, element.Box.HMm), Mm);
        if (split <= 0)
            // qe11: the C# ThaiUR form indents field text by 1 pt (PaddingLeft(1f)) or not at all (header
            // meta lines); 1 mm pushed labels ~1.8 pt right. Checkbox rows add the C# 1 pt indent below.
            // (ThaiUR indents are applied per segment cell below, so fixed mm segments keep their widths.)
            if (!thaiur)
                box = box.PaddingHorizontal(2f);
        box = box.AlignMiddle();
        // qe11: chrome.padRightPt — right inset of the segments (ThaiUR header meta / Date cells).
        var padRight = chrome?.PadRightPt is > 0 and <= 72 ? chrome.PadRightPt.Value : 0f;
        if (padRight > 0)
            box = box.PaddingRight(padRight);

        var fontSize = chrome?.FontSize is > 0 and < 48 ? chrome.FontSize.Value : thaiur ? HemosheetThaiUrStyle.BaseFontSize : 8f;
        var labelStyle = ThaiUrText.Base.FontSize(fontSize);
        var valueStyle = thaiur ? labelStyle : ThaiUrText.Bold.FontSize(fontSize);
        // qe11: segment.fontSize — per-segment font size (ThaiUR vital units are 5.5 pt).
        TextStyle Sized(TextStyle style, HprpFieldRowSegment segment) =>
            segment.FontSize is > 0 and < 72 ? style.FontSize(segment.FontSize.Value) : style;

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
        // qe11: chrome.fitFullHeight — count lines against the full box height (ThaiUR nurse-note rows are
        // MinHeight rows in C#; the border eats ~0.3 mm so a 5.5 mm row would only "fit" one line).
        if (chrome?.FitFullHeight == true)
            innerHMm = Math.Max(3f, element.Box.HMm);
        var innerWMm = element.Box.WMm - 2 * bw / ptPerMm - (split <= 0 && !thaiur ? 4f / ptPerMm : 0f);
        var flexSum = segments.Where(s => !(s.WidthMm is > 0)).Sum(s => s.Flex is > 0 ? s.Flex.Value : 1f);
        var fixedSum = segments.Where(s => s.WidthMm is > 0).Sum(s => s.WidthMm!.Value);
        // qe11 Phase 2: fixed mm segments that add up to (about) the full row width overflow by rounding
        // and QuestPDF then drops the row content — scale them down to fit instead.
        // ThaiUR rows no longer pad the row horizontally (indents are per segment), so fixed segments
        // only share the width inside the borders.
        var fixedAvail = Math.Max(1f, (thaiur && split <= 0 ? element.Box.WMm - 2 * bw / ptPerMm : innerWMm - 1f) - padRight / ptPerMm);
        var fixedScale = fixedSum > fixedAvail ? fixedAvail / fixedSum : 1f;

        box.Row(row =>
        {
            for (var i = 0; i < segments.Count; i++)
            {
                var segment = segments[i];
                var flex = segment.Flex is > 0 ? segment.Flex.Value : 1f;
                var fixedW = segment.WidthMm is > 0 ? segment.WidthMm!.Value : 0f;
                // HEM-1074 (G): a growing row never clamps (unbounded height, no width estimate: nothing to report).
                var slot = grow
                    ? new FitSlot(100_000f, fontSize)
                    : FitSlot.FromMm(innerHMm, fontSize, innerWMm * flex / flexSum - (split > 0 ? 2.4f : 0f), lineHeight: 1f, bold: true);
                var site = new RenderSite(id, string.IsNullOrWhiteSpace(segment.Label) ? $"segment{i + 1}" : segment.Label!.Trim());
                IContainer cell = fixedW > 0 ? row.ConstantItem(fixedW * fixedScale, Mm) : row.RelativeItem(flex);
                if (fixedW <= 0 && flexSum <= 0)
                    continue;
                // qe11: segment.dividerBefore — vertical rule on the segment's left edge, overlaid so the
                // text keeps its position (ThaiUR header row: Diagnosis | Drug Allergy | Date | HD NO.).
                if (segment.DividerBefore == true)
                {
                    var dw = thaiur ? HemosheetThaiUrStyle.BorderWidth : 0.5f;
                    // BorderLeft is drawn over the cell edge and takes no layout width, so the text keeps its
                    // position (a former PaddingLeft(-dw) "give-back" moved it dw pt left of the C# form).
                    cell = cell.ExtendVertical().BorderLeft(dw);
                }
                if (split > 0 && i < segments.Count - 1)
                    cell = cell.BorderRight(split);
                if (split > 0)
                    cell = cell.PaddingHorizontal(1.2f, Mm);
                cell = cell.AlignMiddle();
                if (split <= 0)
                {
                    // qe11: per-segment indent (segment.padLeftPt, else chrome.padLeftPt), in points.
                    var padLeft = segment.PadLeftPt ?? chrome?.PadLeftPt;
                    if (padLeft is > 0 and <= 72)
                        cell = cell.PaddingLeft(padLeft.Value);
                    if (segment.PadRightPt is > 0 and <= 72)
                        cell = cell.PaddingRight(segment.PadRightPt.Value);
                }
                // qe11: chrome.textVAlign "baseline" — lay the text out like a QuestPDF table cell
                // (ThaiUR BP / PR / BT rows are table rows and sit ~2.8 pt higher than Row items).
                if (string.Equals(chrome?.TextVAlign?.Trim(), "baseline", StringComparison.OrdinalIgnoreCase))
                    cell = cell.TranslateY(-(innerHMm * ptPerMm - fontSize) / 2f);
                // qe11: left-aligned segments draw directly in their cell. Wrapping them in AlignLeft made
                // QuestPDF lay the text out at its natural width, so a clamped value ("175/115") lost more
                // characters ("175…") than the C# table cell ("175/1…").
                if (!string.Equals((segment.Align ?? "left").Trim(), "left", StringComparison.OrdinalIgnoreCase))
                    cell = AlignContainer(cell, segment.Align!);
                var kind = (segment.Kind ?? HprpFieldRowSegmentKinds.Text).Trim().ToLowerInvariant();
                if (kind == HprpFieldRowSegmentKinds.Options)
                    ComposeOptions(cell, segment, data, labelStyle, valueStyle, slot, site, fontSize, thaiur);
                else if (segment.LabelAuto == true && !string.IsNullOrWhiteSpace(segment.Label)
                         && (!string.IsNullOrWhiteSpace(segment.Bind) || !string.IsNullOrWhiteSpace(segment.Text)))
                    ComposeLabelAutoText(cell, segment, data, Sized(labelStyle, segment), segment.Regular == true ? Sized(labelStyle, segment) : Sized(valueStyle, segment), thaiur,
                        Sized(labelStyle, segment), Sized(valueStyle, segment));
                else
                    ComposeText(cell, segment, data, Sized(labelStyle, segment), segment.Regular == true ? Sized(labelStyle, segment) : Sized(valueStyle, segment), slot, site, thaiur,
                    Sized(labelStyle, segment), Sized(valueStyle, segment));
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
        float fontSize,
        bool thaiur = false)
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

        if (thaiur)
        {
            // ThaiUR form: SVG checkbox (7 pt) then the option label, laid out as a row.
            cell.Row(r =>
            {
                if (!string.IsNullOrWhiteSpace(segment.Label))
                {
                    r.AutoItem().AlignMiddle().Text(segment.Label!.TrimEnd() + " ").Style(labelStyle);
                }

                for (var i = 0; i < options.Count; i++)
                {
                    var opt = options[i];
                    var on = HprpFieldRowMatching.IsSelected(bound, opt);
                    if (i > 0)
                    {
                        // qe11: optionGapPt / optionTrailGapPt override the 1.5 mm gap between options.
                        var gap = segment.OptionTrailGapPt ?? segment.OptionGapPt;
                        if (gap is >= 0 and <= 72)
                            r.ConstantItem(gap.Value);
                        else
                            r.ConstantItem(1.5f, Mm);
                    }
                    var text = HprpFieldRowMatching.DisplayLabel(opt);
                    var boxPt = segment.CheckboxSizePt is > 0 and <= 36 ? segment.CheckboxSizePt.Value : 6.5f;
                    if (segment.CheckboxEnd == true)
                    {
                        // qe11: label at the left, checkbox at the right edge (ThaiUR AVF/AVG post checks).
                        r.RelativeItem().AlignMiddle().Text(text).Style(labelStyle);
                        r.ConstantItem(segment.CheckboxGapPt is >= 0 and <= 72 ? segment.CheckboxGapPt.Value : 2f);
                        Hemo.Pdf.Sections.Helpers.PdfCheckbox.Render(r, on, sizePt: boxPt);
                        continue;
                    }

                    if (segment.CheckboxFirst == true)
                    {
                        // ThaiUR footer CheckLine: 6.5 pt checkbox, then the label.
                        Hemo.Pdf.Sections.Helpers.PdfCheckbox.Render(r, on, sizePt: boxPt);
                        if (!string.IsNullOrEmpty(text))
                        {
                            r.ConstantItem(segment.CheckboxGapPt is >= 0 and <= 72 ? segment.CheckboxGapPt.Value : 2f); // pt, like ThaiUrText.CheckLine
                            if (segment.OptionLabelWidthMm is > 0 and <= 200)
                                r.ConstantItem(segment.OptionLabelWidthMm.Value, Mm).AlignMiddle().Text(text).Style(labelStyle);
                            else
                                r.AutoItem().AlignMiddle().Text(text).Style(labelStyle);
                        }

                        continue;
                    }

                    // ThaiUR YnCell: letter, then the 7 pt SVG checkbox.
                    if (!string.IsNullOrEmpty(text))
                    {
                        r.AutoItem().AlignMiddle().Text(text).Style(labelStyle);
                        // HEM-1074 (G): checkboxGapPt also sets the letter→box gap (Default form Y/N cells); 1 mm by default.
                        if (segment.CheckboxGapPt is >= 0 and <= 72)
                            r.ConstantItem(segment.CheckboxGapPt.Value);
                        else
                            r.ConstantItem(1f, Mm);
                    }

                    Hemo.Pdf.Sections.Helpers.PdfCheckbox.Render(r, on, sizePt: 7f);
                }

                if (segment.CheckboxEnd != true)
                    r.RelativeItem();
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

    /// <summary>qe11: segment.labelAuto — label as AutoItem, value in the rest (ThaiUR PostVitalCell).</summary>
    private static void ComposeLabelAutoText(
        IContainer cell,
        HprpFieldRowSegment segment,
        JsonElement? data,
        TextStyle labelStyle,
        TextStyle valueStyle,
        bool thaiurStyle,
        TextStyle? labelBase,
        TextStyle? valueBase)
    {
        if (segment.Bold is { } bold)
        {
            if (labelBase is not null)
                labelStyle = bold ? labelBase.Bold() : labelBase.NormalWeight();
        }
        var value = ResolveSegmentValue(segment, data);
        if (string.IsNullOrWhiteSpace(value) && !string.IsNullOrEmpty(segment.EmptyText))
            value = segment.EmptyText;
        if (string.IsNullOrWhiteSpace(value))
            value = segment.BlankLine && !thaiurStyle ? "........................" : (thaiurStyle ? "-" : "\u00A0");
        cell.Row(r =>
        {
            r.AutoItem().AlignMiddle().Text(segment.Label!.TrimEnd() + " ").Style(labelStyle);
            r.RelativeItem().AlignMiddle().Text(value).Style(valueStyle);
        });
    }

    private static void ComposeText(
        IContainer cell,
        HprpFieldRowSegment segment,
        JsonElement? data,
        TextStyle labelStyle,
        TextStyle valueStyle,
        FitSlot slot,
        RenderSite site,
        bool thaiurStyle = false,
        TextStyle? labelBase = null,
        TextStyle? valueBase = null)
    {
        // qe11: segment.bold — explicit weight for this segment's label / value.
        // Only the label takes the weight; the bound value keeps valueStyle (C# bolds "BP" but not "133/67").
        // A label-only segment (or a value-only one) takes it on whatever text it prints.
        if (segment.Bold is { } bold && labelBase is not null && valueBase is not null)
        {
            if (!string.IsNullOrWhiteSpace(segment.Label))
                labelStyle = bold ? labelBase.Bold() : labelBase.NormalWeight();
            else
                valueStyle = bold ? valueBase.Bold() : valueBase.NormalWeight();
        }

        var value = ResolveSegmentValue(segment, data);
        // qe11: segment.emptyText — placeholder for an empty bound value (ThaiUR prints "-").
        if (string.IsNullOrWhiteSpace(value) && !string.IsNullOrEmpty(segment.EmptyText))
            value = segment.EmptyText;

        var cap = string.IsNullOrWhiteSpace(value)
            ? 0
            : PdfFitText.LineCap((string.IsNullOrWhiteSpace(segment.Label) ? "" : segment.LabelWithGap()) + value, slot, site);
        if (thaiurStyle && string.IsNullOrWhiteSpace(value))
        {
            // qe11: the C# ThaiUR form prints a label-only cell as just the label, and an empty value cell as
            // nothing — no trailing label space and no NBSP filler glyph (they showed up as extra spaces in the
            // page text and broke glyph parity).
            if (!string.IsNullOrWhiteSpace(segment.Label))
                cell.Text(segment.Label!.TrimEnd()).Style(labelStyle);
            return;
        }

        cell.Text(t =>
        {
            // qe11: ThaiUR centres the block (AlignCenter container) but keeps wrapped lines left-aligned
            // inside it (C# logo cell: a long unit name's 2nd line starts at the cell's left edge).
            if (thaiurStyle && string.Equals(segment.Align?.Trim(), "center", StringComparison.OrdinalIgnoreCase))
                t.AlignLeft();
            if (cap > 0)
                t.ClampLines(cap, "…");
            if (!string.IsNullOrWhiteSpace(segment.Label))
                t.Span(segment.LabelWithGap()).Style(labelStyle);

            if (!string.IsNullOrWhiteSpace(value))
            {
                t.Span(value).Style(valueStyle);
                return;
            }

            if (segment.BlankLine && !thaiurStyle)
                t.Span("........................").Style(labelStyle);
            else
                t.Span("\u00A0").Style(labelStyle);
        });
    }

    /// <summary>
    /// Bound value (after <c>format</c>) or the segment text when the bind is empty. HEM-1074 Phase 3:
    /// <c>prefix</c> / <c>suffix</c> wrap a non-empty bound value (and the text of an unbound segment) — never an
    /// empty value, the fallback text of a bound segment, or <c>emptyText</c> (applied by the caller).
    /// </summary>
    public static string? ResolveSegmentValue(HprpFieldRowSegment segment, JsonElement? data)
    {
        var value = Hemo.Pdf.Core.Hprp.HprpBindFormat.Apply(ResolveBound(segment.Bind, data), segment.Format);
        if (!string.IsNullOrWhiteSpace(value))
            return Hemo.Pdf.Core.Hprp.HprpBindFormat.Affix(value, segment.Prefix, segment.Suffix);
        if (!string.IsNullOrWhiteSpace(segment.Text))
        {
            var text = segment.Text!.Trim();
            return string.IsNullOrWhiteSpace(segment.Bind)
                ? Hemo.Pdf.Core.Hprp.HprpBindFormat.Affix(text, segment.Prefix, segment.Suffix)
                : text;
        }

        return value;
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
