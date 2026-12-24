using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Header;
using Hemo.Pdf.Core.Rendering;
using Hemo.Pdf.Sections.Helpers;
using Hemo.Pdf.Sections.ThaiUr;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Layouts.Header;

/// <summary>
/// QuestPDF renderer for <see cref="HprpHeaderLayoutModel"/> (designer config-header).
/// Every text sits in a fixed-height band, so values go through <see cref="PdfFitText"/>:
/// a long name/title is clamped with "…" and reported instead of pushing the remaining
/// meta lines and the bottom row out of the header.
/// </summary>
public static class ConfigurableHeaderComposer
{
    private const Unit Mm = Unit.Millimetre;

    /// <summary>Portrait design width used by clinical-header-thaiur fixed columns (mm).</summary>
    private const float DesignContentWidthMm = 206f;

    public static void Compose(
        IContainer container,
        HprpHeaderLayoutModel model,
        float? contentWidthMm = null,
        float? titleFontSizePt = null,
        string? elementId = null)
    {
        var element = string.IsNullOrWhiteSpace(elementId) ? "header" : elementId!;
        var preset = model.Preset;
        var bw = BorderWidth(preset.Chrome);
        var widthScale = contentWidthMm is > 0
            ? contentWidthMm.Value / DesignContentWidthMm
            : 1f;
        var titleStyle = titleFontSizePt is > 0
            ? ThaiUrText.Base.FontSize(titleFontSizePt.Value).Bold().LineHeight(1.15f)
            : ThaiUrText.Title;
        var titleSize = titleFontSizePt is > 0 ? titleFontSizePt.Value : HemosheetThaiUrStyle.TitleFontSize;
        var titleLineHeight = titleFontSizePt is > 0 ? 1.15f : 1f;
        var totalWidthMm = contentWidthMm is > 0 ? contentWidthMm.Value : DesignContentWidthMm;
        var bandWidths = BandWidthsMm(preset.Columns, totalWidthMm, widthScale);
        var bandIndex = 0;

        container.Column(col =>
        {
            col.Item().Height(model.TitleRowHeightMm, Mm).Row(row =>
            {
                foreach (var band in preset.Columns)
                {
                    var bandWidthMm = bandWidths[bandIndex++];
                    var cell = PlaceBand(row, band, widthScale);
                    var kind = band.Kind.Trim().ToLowerInvariant();
                    switch (kind)
                    {
                        case HprpHeaderColumnKinds.Logo:
                            cell.Border(bw).ExtendVertical().AlignMiddle().AlignCenter()
                                .Element(c => DrawLogo(c, model, element, FitSlot.FromMm(model.TitleRowHeightMm, Base, bandWidthMm, 1f)));
                            break;
                        case HprpHeaderColumnKinds.Title:
                            cell.Border(bw).ExtendVertical().AlignMiddle().AlignCenter()
                                .PaddingHorizontal(1.5f)
                                .FitText(
                                    TitleText(model.TitleText),
                                    titleStyle,
                                    FitSlot.FromMm(model.TitleRowHeightMm, titleSize, bandWidthMm - 3f, titleLineHeight, bold: true),
                                    new RenderSite(element, "title"),
                                    align: FitTextAlign.Center);
                            break;
                        case HprpHeaderColumnKinds.Meta:
                            cell.Border(bw).ExtendVertical().PaddingHorizontal(1.5f).AlignTop()
                                .Column(meta => DrawMeta(meta, model, bw, element, bandWidthMm - 3f));
                            break;
                        default:
                            cell.Border(bw).ExtendVertical().AlignMiddle().AlignCenter()
                                .Text(band.Id).Style(ThaiUrText.Base);
                            break;
                    }
                }
            });

            if (model.BottomRowHeightMm <= 0.01f || model.BottomFields.Count == 0)
                return;

            col.Item().Height(model.BottomRowHeightMm, Mm).Row(row =>
            {
                if (model.ShowDateAndHdNo)
                {
                    row.RelativeItem(3).Border(bw).ExtendVertical().PaddingHorizontal(1.5f).AlignMiddle()
                        .Element(c => DrawBottomBand(c, model, element, totalWidthMm * 3f / 4f - 3f));
                    row.RelativeItem(1).Border(bw).ExtendVertical().PaddingHorizontal(1.5f).AlignMiddle()
                        .Row(r =>
                        {
                            r.ConstantItem(22, Mm).AlignMiddle().Text("Date").Style(ThaiUrText.Bold);
                            r.RelativeItem().AlignMiddle()
                                .FitText(
                                    Blank(model.DateText),
                                    ThaiUrText.Base,
                                    FitSlot.FromMm(model.BottomRowHeightMm, Base, totalWidthMm / 4f - 3f - 48f, 1f),
                                    new RenderSite(element, "Date"));
                            r.ConstantItem(12, Mm).AlignMiddle().Text("HD NO.").Style(ThaiUrText.Bold);
                            r.ConstantItem(14, Mm).AlignMiddle()
                                .FitText(
                                    Blank(model.HdNoText),
                                    ThaiUrText.Base,
                                    FitSlot.FromMm(model.BottomRowHeightMm, Base, 14f, 1f),
                                    new RenderSite(element, "HD NO."));
                        });
                }
                else
                {
                    row.RelativeItem().Border(bw).ExtendVertical().PaddingHorizontal(1.5f).AlignMiddle()
                        .Element(c => DrawBottomBand(c, model, element, totalWidthMm - 3f));
                }
            });
        });
    }

    /// <summary>Same text as the former per-line <c>TextDescriptor.Line</c> calls.</summary>
    private static string TitleText(string title)
    {
        var lines = (title ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return string.Concat(lines.Select(l => l + Environment.NewLine));
    }

    private static void DrawBottomBand(IContainer container, HprpHeaderLayoutModel model, string element, float widthMm)
    {
        var rowCount = Math.Max(1, model.BottomRowCount);
        if (rowCount <= 1)
        {
            container.Row(r => DrawBottomFields(r, model.BottomFields, element, model.BottomRowHeightMm, widthMm));
            return;
        }

        var rowH = model.BottomRowHeightMm / rowCount;
        container.Column(col =>
        {
            for (var row = 0; row < rowCount; row++)
            {
                var fields = model.BottomFields.Where(f => f.Row == row).ToList();
                if (fields.Count == 0)
                    continue;
                col.Item().Height(rowH, Mm).Row(r => DrawBottomFields(r, fields, element, rowH, widthMm));
            }
        });
    }

    private static IContainer PlaceBand(RowDescriptor row, HprpHeaderBandColumn band, float widthScale)
    {
        if (band.WidthMm is > 0)
            return row.ConstantItem(band.WidthMm.Value * Math.Max(0.25f, widthScale), Mm);
        return row.RelativeItem(Math.Max(0.1f, band.Weight));
    }

    private static void DrawMeta(ColumnDescriptor meta, HprpHeaderLayoutModel model, float bw, string element, float widthMm)
    {
        _ = bw;
        var lineH = model.TitleRowHeightMm / Math.Max(1, model.MetaLines.Count);
        foreach (var line in model.MetaLines)
        {
            meta.Item().Height(lineH, Mm).AlignMiddle().Row(r =>
            {
                r.ConstantItem(22, Mm).AlignMiddle().Text(line.Label).Style(ThaiUrText.Bold);
                r.RelativeItem().AlignMiddle()
                    .FitText(
                        Blank(line.Value),
                        ThaiUrText.Base,
                        FitSlot.FromMm(lineH, Base, widthMm - 22f - (string.IsNullOrWhiteSpace(line.Label2) ? 0f : 26f), 1f),
                        new RenderSite(element, line.Label));
                if (!string.IsNullOrWhiteSpace(line.Label2))
                {
                    r.ConstantItem(12, Mm).AlignMiddle().Text(line.Label2).Style(ThaiUrText.Bold);
                    r.ConstantItem(14, Mm).AlignMiddle()
                        .FitText(
                            Blank(line.Value2),
                            ThaiUrText.Base,
                            FitSlot.FromMm(lineH, Base, 14f, 1f),
                            new RenderSite(element, line.Label2));
                }
            });
        }
    }

    private static void DrawBottomFields(
        RowDescriptor r,
        IReadOnlyList<HprpHeaderResolvedLine> fields,
        string element,
        float heightMm,
        float widthMm)
    {
        // Same split as the Row below: constant label items, the rest shared by value weights.
        var constantMm = fields.Sum(f => string.IsNullOrWhiteSpace(f.Value) && f.Weight < 0.05f
            ? 12f
            : Math.Min(22, 8 + f.Label.Length));
        var weightSum = fields
            .Where(f => !(string.IsNullOrWhiteSpace(f.Value) && f.Weight < 0.05f))
            .Sum(f => Math.Max(0.1f, f.Weight));
        var unitMm = weightSum > 0 ? Math.Max(0f, widthMm - constantMm) / weightSum : 0f;

        foreach (var field in fields)
        {
            // Label-only tokens (e.g. T/Wk) with tiny weight and empty bind
            if (string.IsNullOrWhiteSpace(field.Value) && field.Weight < 0.05f)
            {
                r.ConstantItem(12, Mm).AlignMiddle().Text(field.Label).Style(ThaiUrText.Bold);
                continue;
            }

            r.ConstantItem(Math.Min(22, 8 + field.Label.Length), Mm).AlignMiddle()
                .Text(field.Label).Style(ThaiUrText.Bold);
            r.RelativeItem(Math.Max(0.1f, field.Weight)).AlignMiddle()
                .FitText(
                    Blank(field.Value),
                    ThaiUrText.Base,
                    FitSlot.FromMm(heightMm, Base, unitMm * Math.Max(0.1f, field.Weight), 1f),
                    new RenderSite(element, field.Label));
        }
    }

    private static void DrawLogo(IContainer c, HprpHeaderLayoutModel model, string element, FitSlot slot)
    {
        if (!string.IsNullOrWhiteSpace(model.LogoBase64))
        {
            try
            {
                var raw = model.LogoBase64!;
                var comma = raw.IndexOf(',');
                if (raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma >= 0)
                    raw = raw[(comma + 1)..];
                c.Image(Convert.FromBase64String(raw)).FitArea();
                return;
            }
            catch
            {
                // fall through
            }
        }

        c.FitText(model.LogoFallbackText, ThaiUrText.Base, slot, new RenderSite(element, "logo"), align: FitTextAlign.Center);
    }

    private const float Base = HemosheetThaiUrStyle.BaseFontSize;

    /// <summary>Band widths (mm) in the same split as <see cref="PlaceBand"/>.</summary>
    private static float[] BandWidthsMm(IReadOnlyList<HprpHeaderBandColumn> bands, float totalMm, float widthScale)
    {
        var result = new float[bands.Count];
        var constant = 0f;
        var weights = 0f;
        for (var i = 0; i < bands.Count; i++)
        {
            if (bands[i].WidthMm is > 0)
            {
                result[i] = bands[i].WidthMm!.Value * Math.Max(0.25f, widthScale);
                constant += result[i];
            }
            else
            {
                weights += Math.Max(0.1f, bands[i].Weight);
            }
        }

        var rest = Math.Max(0f, totalMm - constant);
        for (var i = 0; i < bands.Count; i++)
        {
            if (bands[i].WidthMm is not > 0)
                result[i] = weights > 0 ? rest * Math.Max(0.1f, bands[i].Weight) / weights : 0f;
        }

        return result;
    }

    private static string Blank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "\u00A0" : value;

    private static float BorderWidth(HprpChrome? chrome) =>
        string.IsNullOrWhiteSpace(chrome?.Border)
            ? HemosheetThaiUrStyle.BorderWidth
            : HprpChrome.ResolveBorderWidth(chrome);
}
