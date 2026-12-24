using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Core.Rendering;
using Hemo.Pdf.Sections.Helpers;
using Hemo.Pdf.Sections.ThaiUr;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using System.Text;
using System.Text.Json;

namespace Hemo.Pdf.Layouts.Header;

/// <summary>Banner / label / multi-value meta row for designer canvas.</summary>
public static class ConfigurableBoxTextComposer
{
    private const Unit Mm = Unit.Millimetre;

    public static void Compose(
        IContainer container,
        HprpDesignerElement element,
        JsonElement? data)
    {
        var chrome = element.Chrome;
        var thaiur = HprpChrome.IsThaiUrStyle(chrome);
        var bw = string.IsNullOrWhiteSpace(chrome?.Border)
            ? HemosheetThaiUrStyle.BorderWidth
            : thaiur && chrome!.Border!.Trim().Equals("thin", StringComparison.OrdinalIgnoreCase)
                ? HemosheetThaiUrStyle.BorderWidth
                : HprpChrome.ResolveBorderWidth(chrome);
        var split = HprpChrome.ResolveSegmentBorderWidth(chrome);
        var fill = HprpChrome.FileHeaderFillOrNull(chrome)
            ?? ReportSectionHeaderChrome.Resolve(HemosheetThaiUrStyle.HeaderBackground);

        // HEM-1074 (G): chrome.grow — MinHeight box (C# Default fluid summary cells): text wraps, never clamps.
        var grow = chrome?.Grow == true;
        var thinW = thaiur ? HemosheetThaiUrStyle.BorderWidth : 0.5f;
        IContainer framed;
        if (HprpChrome.HasSideBorderOverrides(chrome))
        {
            var s = HprpChrome.ResolveSideBorderWidths(chrome, bw, thinW);
            framed = container.BorderTop(s.Top).BorderRight(s.Right).BorderBottom(s.Bottom).BorderLeft(s.Left);
        }
        else
        {
            framed = container.Border(bw);
        }
        // Balance spacers (chrome.spacer) paint no background: an opaque white fill covered the
        // neighbouring column border (ThaiUR footer divider beside the right spacer).
        if (chrome?.Spacer != true)
            framed = framed.Background(fill);
        var box = grow
            ? framed.MinHeight(Math.Max(3f, element.Box.HMm), Mm)
            : framed.Height(Math.Max(3f, element.Box.HMm), Mm);
        // qe11 Phase 2: stacked "label\nvalue" items (ThaiUR fluid summary) use the C# cell padding (1 pt).
        var stackedItems = element.Items is { Count: > 0 } its
            && its.Any(it => (ResolveItemValue(it.Bind, it.Text, data, it.Format, it.Prefix, it.Suffix) ?? "").IndexOf('\n') >= 0);
        // qe11: centred ThaiUR box-text (section header bars, logo text) has no horizontal padding in C#
        // (HeaderBar is AlignCenter in the bordered cell); asymmetric padding moved the text ~0.85 pt right.
        if (split <= 0)
            // HEM-1074 (G): a growing stacked cell keeps the C# Padding(1) above/below too (the row height is the
            // content + 2 pt once a value wraps).
            box = stackedItems ? (grow ? box.Padding(1f) : box.PaddingHorizontal(1f))
                : thaiur && !string.Equals((element.Align ?? "center").Trim(), "center", StringComparison.OrdinalIgnoreCase)
                    ? box.PaddingLeft(1f, Mm).PaddingRight(0.5f, Mm)
                : thaiur ? box
                : box.PaddingHorizontal(2f);
        box = box.AlignMiddle();

        var style = ThaiUrText.Bold;
        var labelStyle = ThaiUrText.Base;
        if (chrome?.FontSize is > 0 and < 48)
        {
            style = style.FontSize(chrome.FontSize.Value);
            labelStyle = labelStyle.FontSize(chrome.FontSize.Value);
        }

        // Phase 4.6: fixed-height slot -> clamp to the lines that fit (no-op when it fits) and report.
        const float ptPerMm = 72f / 25.4f;
        var id = string.IsNullOrWhiteSpace(element.Id) ? "box-text" : element.Id!;
        var fontSize = chrome?.FontSize is > 0 and < 48 ? chrome.FontSize.Value : ThaiUrFontSize;
        var innerHMm = Math.Max(3f, element.Box.HMm) - 2 * bw / ptPerMm;
        var innerWMm = element.Box.WMm - 2 * bw / ptPerMm - (split <= 0 ? 4f / ptPerMm : 0f);

        if (element.Items is { Count: > 0 } items)
        {
            var flexSum = items.Sum(it => it.Flex is > 0 ? it.Flex.Value : 1f);
            box.Row(row =>
            {
                for (var i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    var flex = item.Flex is > 0 ? item.Flex.Value : 1f;
                    var slot = grow
                        ? new FitSlot(100_000f, fontSize)
                        : FitSlot.FromMm(innerHMm, fontSize, innerWMm * flex / flexSum - (split > 0 ? 2.4f : 0f), lineHeight: 1f, bold: true);
                    var site = new RenderSite(id, string.IsNullOrWhiteSpace(item.Label) ? $"item{i + 1}" : item.Label!.Trim());
                    IContainer cell = row.RelativeItem(flex);
                    if (split > 0 && i < items.Count - 1)
                        cell = cell.BorderRight(split);
                    if (split > 0)
                        cell = cell.PaddingHorizontal(1.2f, Mm);
                    cell = cell.AlignMiddle();
                    cell = AlignContainer(cell, item.Align ?? "left");
                    ComposeItem(cell, item, data, labelStyle, style, slot, site, grow);
                }
            });
            return;
        }

        var align = (element.Align ?? "center").Trim().ToLowerInvariant();
        box = AlignContainer(box, align);
        // HEM-1074 (G): format "image:WxH" — the bound value is a base64 image (data URL allowed) drawn at W x H mm
        // (FitArea) like the C# Default header logo; no image prints nothing.
        if (TryImageSize(element.Format, out var imageWMm, out var imageHMm))
        {
            var bytes = DecodeImage(data is JsonElement imgRoot && imgRoot.ValueKind == JsonValueKind.Object && !string.IsNullOrWhiteSpace(element.Bind)
                ? ReadBind(imgRoot, element.Bind)
                : null);
            if (bytes is not null)
            {
                try
                {
                    AlignContainer(box.Width(imageWMm, Mm).Height(imageHMm, Mm), align).Image(bytes).FitArea();
                    return;
                }
                catch (Exception)
                {
                    // Not a decodable image: fall through to the fallback / nothing.
                }
            }

            // fallbackBind: no image -> print the fallback text (ThaiUR logo cell: unit name, like the C# header).
            if (!string.IsNullOrWhiteSpace(element.FallbackBind))
            {
                var fallback = data is JsonElement fbRoot && fbRoot.ValueKind == JsonValueKind.Object
                    ? ReadBind(fbRoot, element.FallbackBind)
                    : null;
                if (!string.IsNullOrWhiteSpace(fallback))
                    box.Text(t =>
                {
                    // ThaiUR centres the block (AlignCenter container) but keeps wrapped lines left-aligned,
                    // like the C# logo cell and the field-row this cell replaced.
                    if (thaiur && align == "center")
                        t.AlignLeft();
                    t.Span(fallback).Style(labelStyle);
                });
            }

            return;
        }

        var text = ResolveText(element, data);
        if (string.IsNullOrWhiteSpace(text))
        {
            // HEM-1074 (G): a C#-form (thaiur style) cell without text prints nothing — no NBSP filler glyph.
            if (thaiur)
                return;
            box.Text("\u00A0").Style(style);
            return;
        }

        box.FitText(text, style, FitSlot.FromMm(innerHMm, fontSize, innerWMm, lineHeight: 1f, bold: true), new RenderSite(id, "text"));
    }

    private static bool TryImageSize(string? format, out float wMm, out float hMm)
    {
        wMm = hMm = 0f;
        var f = (format ?? "").Trim();
        if (!f.StartsWith("image:", StringComparison.OrdinalIgnoreCase))
            return false;
        var parts = f[6..].Split('x', 'X');
        return parts.Length == 2
            && float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out wMm)
            && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out hMm)
            && wMm is > 0 and < 300 && hMm is > 0 and < 300;
    }

    private static byte[]? DecodeImage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var comma = raw.IndexOf(',');
        if (raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma >= 0)
            raw = raw[(comma + 1)..];
        try
        {
            return Convert.FromBase64String(raw.Trim());
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static string ResolveText(HprpDesignerElement element, JsonElement? data)
    {
        if (element.Items is { Count: > 0 } items)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < items.Count; i++)
            {
                if (i > 0)
                    sb.Append("  ");
                sb.Append(FormatItemPlain(items[i], data));
            }

            return sb.ToString().Trim();
        }

        if (!string.IsNullOrWhiteSpace(element.Bind) && data is JsonElement root && root.ValueKind == JsonValueKind.Object)
        {
            var fromBind = Hemo.Pdf.Core.Hprp.HprpBindFormat.Apply(ReadBind(root, element.Bind), element.Format);
            if (!string.IsNullOrWhiteSpace(fromBind))
                return Hemo.Pdf.Core.Hprp.HprpBindFormat.Affix(fromBind, element.Prefix, element.Suffix)!;
        }

        // HEM-1074 Phase 3: with a bind, text is the fallback for an empty value and takes no prefix / suffix;
        // without a bind it is the value itself and does.
        return string.IsNullOrWhiteSpace(element.Bind)
            ? Hemo.Pdf.Core.Hprp.HprpBindFormat.Affix(element.Text ?? "", element.Prefix, element.Suffix) ?? ""
            : element.Text ?? "";
    }

    public static string FormatItemPlain(HprpBoxTextItem item, JsonElement? data)
    {
        var sb = new StringBuilder();
        AppendLabeledValue(sb, item.Label, ResolveItemValue(item.Bind, item.Text, data, item.Format, item.Prefix, item.Suffix));
        AppendLabeledValue(sb, item.Label2, ResolveItemValue(item.Bind2, item.Text2, data, item.Format, item.Prefix, item.Suffix));
        return sb.ToString().Trim();
    }

    private static void ComposeItem(
        IContainer cell,
        HprpBoxTextItem item,
        JsonElement? data,
        TextStyle labelStyle,
        TextStyle valueStyle,
        FitSlot slot,
        RenderSite site,
        bool grow = false)
    {
        var primary = ResolveItemValue(item.Bind, item.Text, data, item.Format, item.Prefix, item.Suffix);
        var stacked = !string.IsNullOrWhiteSpace(primary)
            && primary.IndexOf('\n') >= 0
            && string.IsNullOrWhiteSpace(item.Label)
            && string.IsNullOrWhiteSpace(item.Label2)
            && string.IsNullOrWhiteSpace(item.Bind2)
            && string.IsNullOrWhiteSpace(item.Text2);
        if (stacked)
        {
            cell.Column(col =>
            {
                var lineIndex = 0;
                foreach (var line in primary!.Split('\n'))
                {
                    var text = line.Trim();
                    if (text.Length == 0)
                        continue;
                    // qe11 Phase 2: ThaiUR fluid summary — bold label line, regular value line, one line each.
                    var lineStyle = lineIndex++ == 0 ? valueStyle : labelStyle;
                    col.Item().AlignCenter().Text(t =>
                    {
                        if (!grow)
                            t.ClampLines(1, "\u2026");
                        t.Span(text).Style(lineStyle);
                    });
                }
            });
            return;
        }

        var cap = PdfFitText.LineCap(FormatItemPlain(item, data), slot, site);
        if (cap <= 0)
        {
            cell.ScaleToFit().Text(t =>
            {
                t.ClampLines(1, "…");
                WriteItemSpans(t, item, data, labelStyle, valueStyle);
            });
            return;
        }

        cell.Text(t =>
        {
            t.ClampLines(cap, "…");
            WriteItemSpans(t, item, data, labelStyle, valueStyle);
        });
    }

    private static void WriteItemSpans(
        TextDescriptor t,
        HprpBoxTextItem item,
        JsonElement? data,
        TextStyle labelStyle,
        TextStyle valueStyle)
    {
        WriteLabeledValue(t, item.Label, ResolveItemValue(item.Bind, item.Text, data, item.Format, item.Prefix, item.Suffix), labelStyle, valueStyle);
        WriteLabeledValue(t, item.Label2, ResolveItemValue(item.Bind2, item.Text2, data, item.Format, item.Prefix, item.Suffix), labelStyle, valueStyle);
        if (string.IsNullOrWhiteSpace(item.Label)
            && string.IsNullOrWhiteSpace(item.Label2)
            && string.IsNullOrWhiteSpace(ResolveItemValue(item.Bind, item.Text, data, item.Format, item.Prefix, item.Suffix))
            && string.IsNullOrWhiteSpace(ResolveItemValue(item.Bind2, item.Text2, data, item.Format, item.Prefix, item.Suffix)))
        {
            t.Span("\u00A0");
        }
    }

    private static void WriteLabeledValue(
        TextDescriptor t,
        string? label,
        string? value,
        TextStyle labelStyle,
        TextStyle valueStyle)
    {
        if (!string.IsNullOrWhiteSpace(label))
            t.Span(label.TrimEnd() + " ").Style(labelStyle);
        if (!string.IsNullOrWhiteSpace(value))
            t.Span(value).Style(valueStyle);
    }

    private static void AppendLabeledValue(StringBuilder sb, string? label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(label))
        {
            if (sb.Length > 0)
                sb.Append(' ');
            sb.Append(label.TrimEnd());
        }

        if (!string.IsNullOrWhiteSpace(value))
        {
            if (sb.Length > 0)
                sb.Append(' ');
            sb.Append(value);
        }
    }

    private static string? ResolveItemValue(
        string? bind,
        string? text,
        JsonElement? data,
        string? format,
        string? prefix = null,
        string? suffix = null)
    {
        if (!string.IsNullOrWhiteSpace(bind) && data is JsonElement root && root.ValueKind == JsonValueKind.Object)
        {
            var fromBind = Hemo.Pdf.Core.Hprp.HprpBindFormat.Apply(ReadBind(root, bind), format);
            if (!string.IsNullOrWhiteSpace(fromBind))
                return Hemo.Pdf.Core.Hprp.HprpBindFormat.Affix(fromBind, prefix, suffix);
        }

        if (string.IsNullOrWhiteSpace(text))
            return null;
        // HEM-1074 Phase 3: fallback text of a bound item takes no prefix / suffix (same rule as box-text).
        return string.IsNullOrWhiteSpace(bind) ? Hemo.Pdf.Core.Hprp.HprpBindFormat.Affix(text, prefix, suffix) : text;
    }

    private static string? ReadBind(JsonElement root, string? bind)
    {
        if (string.IsNullOrWhiteSpace(bind))
            return null;
        var path = bind.Trim();
        if (!path.StartsWith("$", StringComparison.Ordinal))
            path = "$." + path.TrimStart('.');
        var selected = Hemo.Pdf.Core.Hprp.HprpJsonPath.Select(root, path);
        return Hemo.Pdf.Core.Hprp.HprpJsonPath.AsString(selected);
    }

    // ThaiUrText.Base size when the chrome does not set one.
    private const float ThaiUrFontSize = HemosheetThaiUrStyle.BaseFontSize;

    private static IContainer AlignContainer(IContainer box, string align) =>
        align.Trim().ToLowerInvariant() switch
        {
            "left" => box.AlignLeft(),
            "right" => box.AlignRight(),
            _ => box.AlignCenter(),
        };
}
