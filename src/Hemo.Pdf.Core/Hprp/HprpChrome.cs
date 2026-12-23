using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Context;
using System.Globalization;
using System.Text.Json.Serialization;

namespace Hemo.Pdf.Core.Hprp;

public enum HprpHeaderAlign
{
    Middle,
    Top,
    Bottom,
}

/// <summary>
/// File-driven table chrome for primitive blocks and hemosheet section nodes.
/// Omitted fields keep engine / branding defaults.
/// </summary>
public sealed class HprpChrome
{
    public const string BrandingHeaderFill = "$branding.sectionHeaderBackground";

    [JsonPropertyName("headerFill")]
    public string? HeaderFill { get; init; }

    /// <summary><c>none</c>, <c>thin</c> (default), or <c>medium</c>.</summary>
    [JsonPropertyName("border")]
    public string? Border { get; init; }

    /// <summary>
    /// Vertical divider between <c>field-row</c> segments / <c>box-text</c> items.
    /// Omitted or <c>none</c> = off; <c>thin</c> / <c>medium</c> paint a split inside that row.
    /// Prefer <see cref="SplitAtMm"/> on a <c>group</c> when the line must run the full column height.
    /// </summary>
    [JsonPropertyName("segmentBorder")]
    public string? SegmentBorder { get; init; }

    [JsonPropertyName("fontSize")]
    public float? FontSize { get; init; }

    /// <summary>
    /// When true, annual/monthly group blocks are hard-clamped to the budgeted height
    /// and cell text is clipped so a wrapped cell cannot push later rows out of a fixed box.
    /// Default (omitted / false) keeps current wrapping behaviour for other templates.
    /// </summary>
    [JsonPropertyName("clipOverflow")]
    public bool? ClipOverflow { get; init; }

    /// <summary>
    /// Max lines of body cell text when <see cref="ClipOverflow"/> is set.
    /// Omitted / 0 = clip to the slot height only.
    /// </summary>
    [JsonPropertyName("cellMaxLines")]
    public int? CellMaxLines { get; init; }

    [JsonPropertyName("rowHeightMm")]
    public float? RowHeightMm { get; init; }

    /// <summary>
    /// Full-height vertical divider, millimetres from the left of this block.
    /// Drawn once on a <c>group</c> frame (clinical-04 Date/Time column) so the line
    /// is continuous — not a per-row segment tick. 0 / omitted = none.
    /// </summary>
    [JsonPropertyName("splitAtMm")]
    public float? SplitAtMm { get; init; }

    /// <summary>Relative weights per column; <c>*</c> = 1. Tokens ending in <c>mm</c> are constant mm.</summary>
    [JsonPropertyName("columnWidths")]
    public IReadOnlyList<string>? ColumnWidths { get; init; }

    /// <summary>
    /// Vertical band weights inside a cell (e.g. clinical-05 SOAP S:O:A:P).
    /// Omitted = widget default.
    /// </summary>
    [JsonPropertyName("bandWeights")]
    public IReadOnlyList<float>? BandWeights { get; init; }

    /// <summary>Table column-header bar height (mm). Omitted = widget default.</summary>
    [JsonPropertyName("headerHeightMm")]
    public float? HeaderHeightMm { get; init; }

    /// <summary><c>top</c>, <c>middle</c> (default), or <c>bottom</c> for header label vertical align.</summary>
    [JsonPropertyName("headerAlign")]
    public string? HeaderAlign { get; init; }

    /// <summary>Uniform inset inside the header cell (mm). Omitted = 0.</summary>
    [JsonPropertyName("headerPaddingMm")]
    public float? HeaderPaddingMm { get; init; }

    /// <summary>
    /// Consent dense slice: <c>full</c> (default), <c>intro</c> (signer fill-in; header already has the title),
    /// or <c>closing</c> (signature grid). Body paragraphs live in designer <c>narrative</c>.
    /// </summary>
    [JsonPropertyName("contentMode")]
    public string? ContentMode { get; init; }

    /// <summary>Skip this many resolved narrative paragraphs (0 = from the start).</summary>
    [JsonPropertyName("paragraphFrom")]
    public int? ParagraphFrom { get; init; }

    /// <summary>Take this many paragraphs after <see cref="ParagraphFrom"/>. Omitted = remainder.</summary>
    [JsonPropertyName("paragraphCount")]
    public int? ParagraphCount { get; init; }

    /// <summary>Skip this many bound data-grid rows (0 = from the start).</summary>
    [JsonPropertyName("rowFrom")]
    public int? RowFrom { get; init; }

    /// <summary>Take this many rows after <see cref="RowFrom"/>. Omitted = remainder.</summary>
    [JsonPropertyName("rowCount")]
    public int? RowCount { get; init; }

    /// <summary>
    /// Vertical snap inside the content band: <c>top</c> (default, document flow) or
    /// <c>bottom</c> / <c>end</c> (push to the bottom of remaining page space).
    /// </summary>
    [JsonPropertyName("vAlign")]
    public string? VAlign { get; init; }

    /// <summary>
    /// Designer <c>narrative</c> only: grow with the paragraphs and continue on the next page(s)
    /// at paragraph boundaries instead of clipping at the box bottom. <c>box.hMm</c> becomes the
    /// minimum height (Phase 5, clinical-08 consent).
    /// </summary>
    [JsonPropertyName("flowParagraphs")]
    public bool? FlowParagraphs { get; init; }

    /// <summary>
    /// qe11 Phase 2: <c>thaiur</c> draws box-text / field-row with the dense ThaiUR form metrics
    /// (0.4 pt borders, 1 mm left padding, regular-weight values, 7.5 pt, SVG checkboxes like the C# form).
    /// </summary>
    [JsonPropertyName("style")]
    public string? Style { get; init; }

    /// <summary>
    /// qe11 Phase 2: config-table column widths in mm (same order as the preset columns). When the list
    /// matches the column count and sums to more than 0, columns are sized in mm; the last entry may be
    /// <c>"*"</c> to take the remaining width. Overrides the preset weights.
    /// </summary>
    [JsonPropertyName("columnWidthsMm")]
    public IReadOnlyList<string>? ColumnWidthsMm { get; init; }

    /// <summary>
    /// qe11 Phase 2: config-table header layout. <c>units</c> prints each column title with its
    /// <c>unit</c> underneath (ThaiUR dialysis header).
    /// </summary>
    [JsonPropertyName("headerStyle")]
    public string? HeaderStyle { get; init; }

    /// <summary>
    /// qe11 Phase 2: config-table — freedom row count follows the length of the bound array at this path
    /// (min 1), and the table box grows with it (ThaiUR nursing plan / medication lines).
    /// </summary>
    [JsonPropertyName("rowsFromBind")]
    public string? RowsFromBind { get; init; }

    /// <summary>qe11: default left indent (pt) for the segments of a field-row; a segment's own padLeftPt wins.</summary>
    [JsonPropertyName("padLeftPt")]
    public float? PadLeftPt { get; init; }

    /// <summary>
    /// qe11: count text lines against the full box height instead of the height minus the borders
    /// (ThaiUR nurse-note rows: two wrapped lines draw inside a 5.5 mm row like the C# MinHeight row).
    /// </summary>
    [JsonPropertyName("fitFullHeight")]
    public bool? FitFullHeight { get; init; }

    /// <summary>
    /// qe11: bind of the text whose C# wrap estimate (ceil(chars / 56), max 4 lines) reserves
    /// (lines - 1) × 3.4 mm in the balance-columns spacers, like ThaiUR NurseNotesFloorHeightMm.
    /// </summary>
    [JsonPropertyName("wrapReserveBind")]
    public string? WrapReserveBind { get; init; }

    /// <summary>qe11: "column" marks a footer column whose <c>spacer</c> child absorbs the height gap to its balance sibling.</summary>
    [JsonPropertyName("balance")]
    public string? Balance { get; init; }

    /// <summary>qe11: this child is the spacer of its balance column.</summary>
    [JsonPropertyName("spacer")]
    public bool? Spacer { get; init; }

    /// <summary>qe11: vertical alignment of config-table body cells: "middle" centres the text (ThaiUR tables); default top.</summary>
    [JsonPropertyName("cellVAlign")]
    public string? CellVAlign { get; init; }

    /// <summary>
    /// qe11: right inset (pt) of a field-row's segments (ThaiUR header meta / Date cells use
    /// PaddingHorizontal(1.5), so the right-hand Age / HD NO. columns sit 1.5 pt in from the cell edge).
    /// </summary>
    [JsonPropertyName("padRightPt")]
    public float? PadRightPt { get; init; }

    /// <summary>
    /// qe11: vertical alignment of a field-row's text: "middle" (default) or "baseline" — baseline puts the
    /// text where a QuestPDF table cell with AlignMiddle does (ThaiUR BP / PR / BT vital rows).
    /// </summary>
    [JsonPropertyName("textVAlign")]
    public string? TextVAlign { get; init; }

    /// <summary>qe11: budget-only slack (mm) reserved above the fill dialysis table, like the C# top-band slack.</summary>
    /// <summary>
    /// qe11: field-row — draw a bottom rule ("thin" / "medium") under the row without a full box border
    /// (ThaiUR draws one under the Pain score row). Unset / "none" draws nothing.
    /// </summary>
    [JsonPropertyName("borderTop")]
    public string? BorderTop { get; init; }

    [JsonPropertyName("borderRight")]
    public string? BorderRight { get; init; }

    [JsonPropertyName("borderBottom")]
    public string? BorderBottom { get; init; }

    [JsonPropertyName("borderLeft")]
    public string? BorderLeft { get; init; }

    /// <summary>
    /// qe11: config-table — "vertical" draws only the left/right rules of body cells (no horizontal rules
    /// between rows), as the ThaiUR medication table does. Unset keeps full cell borders.
    /// </summary>
    [JsonPropertyName("rowBorders")]
    public string? RowBorders { get; init; }

    [JsonPropertyName("budgetSlackMm")]
    public float? BudgetSlackMm { get; init; }

    /// <summary>
    /// HEM-1074 (G): top inset (pt) of a column group's children (Default header patient card:
    /// C# PaddingVertical(1) above its meta lines).
    /// </summary>
    [JsonPropertyName("padTopPt")]
    public float? PadTopPt { get; init; }

    /// <summary>
    /// HEM-1074 (G): grow with the content like a C# MinHeight item. On a field-row: the box height is a
    /// minimum and long text wraps instead of being clamped. On a column group: the children flow in a
    /// column (each at least its own height) inside chrome.padLeftPt / padRightPt / padTopPt
    /// (Default header patient card: C# PaddingHorizontal(1.5).PaddingVertical(1) column of MinHeight lines).
    /// </summary>
    [JsonPropertyName("grow")]
    public bool? Grow { get; init; }

    /// <summary>
    /// HEM-1074 (G): config-table — the form truncates long cell text with "…" by design (C# Default dialysis Note:
    /// DialysisNoteMaxLines = 1, clamped without a notice), so a clamped cell is not reported as a render warning.
    /// Unset keeps reporting every clamp.
    /// </summary>
    [JsonPropertyName("ellipsisByDesign")]
    public bool? EllipsisByDesign { get; init; }

    public HprpChrome()
    {
    }

    private HprpChrome(HprpChrome o)
    {
        HeaderFill = o.HeaderFill;
        Border = o.Border;
        SegmentBorder = o.SegmentBorder;
        FontSize = o.FontSize;
        ClipOverflow = o.ClipOverflow;
        CellMaxLines = o.CellMaxLines;
        RowHeightMm = o.RowHeightMm;
        SplitAtMm = o.SplitAtMm;
        ColumnWidths = o.ColumnWidths;
        BandWeights = o.BandWeights;
        HeaderHeightMm = o.HeaderHeightMm;
        HeaderAlign = o.HeaderAlign;
        HeaderPaddingMm = o.HeaderPaddingMm;
        ContentMode = o.ContentMode;
        ParagraphFrom = o.ParagraphFrom;
        ParagraphCount = o.ParagraphCount;
        RowFrom = o.RowFrom;
        RowCount = o.RowCount;
        VAlign = o.VAlign;
        FlowParagraphs = o.FlowParagraphs;
        Style = o.Style;
        ColumnWidthsMm = o.ColumnWidthsMm;
        HeaderStyle = o.HeaderStyle;
        RowsFromBind = o.RowsFromBind;
        PadLeftPt = o.PadLeftPt;
        FitFullHeight = o.FitFullHeight;
        WrapReserveBind = o.WrapReserveBind;
        Balance = o.Balance;
        Spacer = o.Spacer;
        BudgetSlackMm = o.BudgetSlackMm;
        BorderTop = o.BorderTop;
        BorderRight = o.BorderRight;
        BorderBottom = o.BorderBottom;
        BorderLeft = o.BorderLeft;
        RowBorders = o.RowBorders;
        CellVAlign = o.CellVAlign;
        TextVAlign = o.TextVAlign;
        PadRightPt = o.PadRightPt;
        PadTopPt = o.PadTopPt;
        Grow = o.Grow;
        EllipsisByDesign = o.EllipsisByDesign;
    }

    public static bool IsThaiUrStyle(HprpChrome? chrome) =>
        string.Equals(chrome?.Style?.Trim(), "thaiur", StringComparison.OrdinalIgnoreCase);

    /// <summary>Copy with a new narrative paragraph window (every other field kept).</summary>
    public HprpChrome WithParagraphWindow(int? paragraphFrom, int? paragraphCount) =>
        new(this) { ParagraphFrom = paragraphFrom, ParagraphCount = paragraphCount };

    public static bool IsSnapBottom(HprpChrome? chrome)
    {
        var v = chrome?.VAlign?.Trim().ToLowerInvariant();
        return v is "bottom" or "end";
    }

    public static string ResolveHeaderFill(
        HprpChrome? chrome,
        PdfReportContext? context,
        string fallback)
    {
        var raw = chrome?.HeaderFill?.Trim();
        if (!string.IsNullOrWhiteSpace(raw)
            && !string.Equals(raw, BrandingHeaderFill, StringComparison.OrdinalIgnoreCase))
        {
            var fromFile = ReportSectionHeaderChrome.Normalize(raw);
            if (fromFile is not null)
                return fromFile;
        }

        return ReportSectionHeaderChrome.Resolve(context, fallback);
    }

    /// <summary>Hex from the file only — null means keep ambient branding.</summary>
    public static string? FileHeaderFillOrNull(HprpChrome? chrome)
    {
        var raw = chrome?.HeaderFill?.Trim();
        if (string.IsNullOrWhiteSpace(raw)
            || string.Equals(raw, BrandingHeaderFill, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return ReportSectionHeaderChrome.Normalize(raw);
    }

    /// <summary>
    /// First file hex on body/section nodes. Skips <see cref="BrandingHeaderFill"/>
    /// and nodes gated by <c>when</c> still count — the color lives in the pack even
    /// when the grid is not bound.
    /// </summary>
    public static string? FirstFileHeaderFillFromLayout(HprpLayout? layout)
    {
        if (layout is null)
            return null;

        foreach (var node in layout.Body)
        {
            var fill = FileHeaderFillOrNull(node.Chrome);
            if (fill is not null)
                return fill;
        }

        foreach (var section in layout.Sections)
        {
            var fill = FileHeaderFillOrNull(section.Chrome);
            if (fill is not null)
                return fill;
        }

        return null;
    }

    public static float ResolveBorderWidth(HprpChrome? chrome) =>
        chrome?.Border?.Trim().ToLowerInvariant() switch
        {
            "none" => 0f,
            "medium" => 1f,
            _ => 0.5f,
        };

    public static bool HasSideBorderOverrides(HprpChrome? chrome) =>
        !string.IsNullOrWhiteSpace(chrome?.BorderTop)
        || !string.IsNullOrWhiteSpace(chrome?.BorderRight)
        || !string.IsNullOrWhiteSpace(chrome?.BorderBottom)
        || !string.IsNullOrWhiteSpace(chrome?.BorderLeft);

    public static bool HasNonBottomSideBorderOverrides(HprpChrome? chrome) =>
        !string.IsNullOrWhiteSpace(chrome?.BorderTop)
        || !string.IsNullOrWhiteSpace(chrome?.BorderRight)
        || !string.IsNullOrWhiteSpace(chrome?.BorderLeft);

    private static float ResolveSideWidth(string? token, float fallback, float thinWidth) =>
        string.IsNullOrWhiteSpace(token)
            ? fallback
            : token.Trim().ToLowerInvariant() switch
            {
                "none" => 0f,
                "thin" => thinWidth,
                "medium" => 1f,
                _ => fallback,
            };

    public static (float Top, float Right, float Bottom, float Left) ResolveSideBorderWidths(
        HprpChrome? chrome,
        float baseWidth,
        float thinWidth = 0.5f) =>
        (
            ResolveSideWidth(chrome?.BorderTop, baseWidth, thinWidth),
            ResolveSideWidth(chrome?.BorderRight, baseWidth, thinWidth),
            ResolveSideWidth(chrome?.BorderBottom, baseWidth, thinWidth),
            ResolveSideWidth(chrome?.BorderLeft, baseWidth, thinWidth)
        );

    /// <summary>Omitted / unknown / <c>none</c> → 0 (no inner split).</summary>
    public static float ResolveSegmentBorderWidth(HprpChrome? chrome) =>
        chrome?.SegmentBorder?.Trim().ToLowerInvariant() switch
        {
            "thin" => 0.5f,
            "medium" => 1f,
            _ => 0f,
        };

    /// <summary>Omitted / 0 → no group-level vertical divider.</summary>
    public static float ResolveSplitAtMm(HprpChrome? chrome) =>
        chrome?.SplitAtMm is > 0 and <= HprpBox.MaxMm ? chrome.SplitAtMm.Value : 0f;

    public static float ResolveFontSize(HprpChrome? chrome, float fallback) =>
        chrome?.FontSize is > 0 and < 48 ? chrome.FontSize.Value : fallback;

    public static IReadOnlyList<float> ParseColumnWeights(IReadOnlyList<string>? widths, int columnCount)
    {
        if (widths is null || widths.Count != columnCount || columnCount <= 0)
            return [];

        var result = new float[columnCount];
        for (var i = 0; i < columnCount; i++)
        {
            var token = widths[i]?.Trim() ?? "";
            if (token.Length == 0 || token == "*")
            {
                result[i] = 1f;
                continue;
            }

            if (token.EndsWith("mm", StringComparison.OrdinalIgnoreCase))
                token = token[..^2].Trim();

            if (!float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                || value <= 0)
            {
                return [];
            }

            result[i] = value;
        }

        return result;
    }

    public static void Validate(HprpChrome? chrome, string path, List<string> errors)
    {
        if (chrome is null)
            return;

        var fill = chrome.HeaderFill?.Trim();
        if (!string.IsNullOrWhiteSpace(fill)
            && !string.Equals(fill, BrandingHeaderFill, StringComparison.OrdinalIgnoreCase)
            && ReportSectionHeaderChrome.Normalize(fill) is null)
        {
            errors.Add($"{path}.headerFill must be #RRGGBB or {BrandingHeaderFill}.");
        }

        var border = chrome.Border?.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(border)
            && border is not ("none" or "thin" or "medium"))
        {
            errors.Add($"{path}.border must be none, thin, or medium.");
        }

        var segmentBorder = chrome.SegmentBorder?.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(segmentBorder)
            && segmentBorder is not ("none" or "thin" or "medium"))
        {
            errors.Add($"{path}.segmentBorder must be none, thin, or medium.");
        }

        foreach (var (sideName, sideRaw) in new[]
        {
            ("borderTop", chrome.BorderTop),
            ("borderRight", chrome.BorderRight),
            ("borderBottom", chrome.BorderBottom),
            ("borderLeft", chrome.BorderLeft),
        })
        {
            var side = sideRaw?.Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(side)
                && side is not ("none" or "thin" or "medium"))
            {
                errors.Add($"{path}.{sideName} must be none, thin, or medium.");
            }
        }

        var rowBorders = chrome.RowBorders?.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(rowBorders)
            && rowBorders is not ("all" or "vertical"))
        {
            errors.Add($"{path}.rowBorders must be all or vertical.");
        }

        if (chrome.FontSize is <= 0 or >= 48)
            errors.Add($"{path}.fontSize must be between 0 and 48.");

        if (chrome.CellMaxLines is < 1 or > 20)
            errors.Add($"{path}.cellMaxLines must be between 1 and 20.");

        if (chrome.RowHeightMm is <= 0 or > 200)
            errors.Add($"{path}.rowHeightMm must be between 0 and 200.");

        if (chrome.SplitAtMm is < 0 or > HprpBox.MaxMm)
            errors.Add($"{path}.splitAtMm must be between 0 and {HprpBox.MaxMm}.");

        if (chrome.HeaderHeightMm is <= 0 or > HprpBox.MaxMm)
            errors.Add($"{path}.headerHeightMm must be between 0 and {HprpBox.MaxMm}.");

        var align = chrome.HeaderAlign?.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(align)
            && align is not ("top" or "middle" or "bottom"))
        {
            errors.Add($"{path}.headerAlign must be top, middle, or bottom.");
        }

        if (chrome.HeaderPaddingMm is < 0 or > HprpBox.MaxMm)
            errors.Add($"{path}.headerPaddingMm must be between 0 and {HprpBox.MaxMm}.");

        var contentMode = chrome.ContentMode?.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(contentMode)
            && contentMode is not ("full" or "intro" or "closing"))
        {
            errors.Add($"{path}.contentMode must be full, intro, or closing.");
        }

        if (chrome.ParagraphFrom is < 0)
            errors.Add($"{path}.paragraphFrom must be 0 or greater.");

        if (chrome.ParagraphCount is < 0)
            errors.Add($"{path}.paragraphCount must be 0 or greater.");

        if (chrome.RowFrom is < 0)
            errors.Add($"{path}.rowFrom must be 0 or greater.");

        if (chrome.RowCount is < 0)
            errors.Add($"{path}.rowCount must be 0 or greater.");

        var vAlign = chrome.VAlign?.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(vAlign) && vAlign is not ("top" or "bottom" or "end"))
            errors.Add($"{path}.vAlign must be top, bottom, or end.");

        if (chrome.BandWeights is { Count: > 0 } bands)
        {
            if (bands.Any(w => w <= 0 || float.IsNaN(w) || float.IsInfinity(w)))
                errors.Add($"{path}.bandWeights must be positive finite numbers.");
        }
    }

    public static float ResolveHeaderHeightMm(HprpChrome? chrome, float fallback) =>
        chrome?.HeaderHeightMm is > 0 and <= HprpBox.MaxMm
            ? chrome.HeaderHeightMm.Value
            : fallback;

    /// <summary>Omitted / unknown → middle (engine default).</summary>
    public static HprpHeaderAlign ResolveHeaderAlign(HprpChrome? chrome) =>
        chrome?.HeaderAlign?.Trim().ToLowerInvariant() switch
        {
            "top" => HprpHeaderAlign.Top,
            "bottom" => HprpHeaderAlign.Bottom,
            _ => HprpHeaderAlign.Middle,
        };

    public static float ResolveHeaderPaddingMm(HprpChrome? chrome) =>
        chrome?.HeaderPaddingMm is >= 0 and <= HprpBox.MaxMm
            ? chrome.HeaderPaddingMm.Value
            : 0f;

    /// <summary>
    /// Parses mixed constant-mm / relative column tokens.
    /// Empty result = invalid or omitted — caller keeps defaults.
    /// </summary>
    public static IReadOnlyList<(bool ConstantMm, float Value)> ParseMixedColumns(IReadOnlyList<string>? widths)
    {
        if (widths is null || widths.Count == 0)
            return [];

        var parsed = new List<(bool ConstantMm, float Value)>(widths.Count);
        foreach (var raw in widths)
        {
            var token = raw?.Trim() ?? "";
            if (token.Length == 0)
                return [];

            var constant = token.EndsWith("mm", StringComparison.OrdinalIgnoreCase);
            if (constant)
                token = token[..^2].Trim();
            else if (token == "*")
                token = "1";

            if (!float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                || value <= 0)
            {
                return [];
            }

            parsed.Add((constant, value));
        }

        return parsed;
    }

    /// <summary>
    /// Row cell widths: <c>32mm</c> constant, <c>40%</c> relative (percent weight),
    /// <c>*</c> remaining relative (100 − sum of percents, or 1 when no percents).
    /// </summary>
    public static IReadOnlyList<(bool ConstantMm, float Value)> ParseRowCellWidths(IReadOnlyList<string>? widths)
    {
        if (widths is null || widths.Count == 0)
            return [];

        var parsed = new List<(bool ConstantMm, float Value, bool Percent)>(widths.Count);
        var percentSum = 0f;
        var starCount = 0;
        foreach (var raw in widths)
        {
            var token = raw?.Trim() ?? "";
            if (token.Length == 0)
                return [];

            if (token == "*")
            {
                parsed.Add((false, 1f, false));
                starCount++;
                continue;
            }

            var constant = token.EndsWith("mm", StringComparison.OrdinalIgnoreCase);
            var percent = !constant && token.EndsWith("%", StringComparison.OrdinalIgnoreCase);
            if (constant)
                token = token[..^2].Trim();
            else if (percent)
                token = token[..^1].Trim();

            if (!float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                || value <= 0)
            {
                return [];
            }

            if (percent)
                percentSum += value;

            parsed.Add((constant, value, percent));
        }

        var starWeight = starCount > 0
            ? Math.Max(100f - percentSum, 1f) / starCount
            : 1f;

        var result = new List<(bool ConstantMm, float Value)>(parsed.Count);
        foreach (var (constant, value, percent) in parsed)
        {
            if (constant)
            {
                result.Add((true, value));
                continue;
            }

            if (percent)
            {
                result.Add((false, value));
                continue;
            }

            result.Add((false, starWeight));
        }

        return result;
    }

    public static IReadOnlyList<float> ResolveBandWeights(
        IReadOnlyList<float>? configured,
        IReadOnlyList<float> defaults)
    {
        if (configured is null || configured.Count == 0)
            return defaults;

        if (configured.Any(w => w <= 0 || float.IsNaN(w) || float.IsInfinity(w)))
            return defaults;

        return configured;
    }

    /// <summary>
    /// Overlay element chrome onto preset chrome; null overlay fields keep the base value.
    /// </summary>
    public static HprpChrome? Merge(HprpChrome? bas, HprpChrome? overlay)
    {
        if (overlay is null)
            return bas;
        if (bas is null)
            return overlay;

        return new HprpChrome
        {
            HeaderFill = overlay.HeaderFill ?? bas.HeaderFill,
            Border = overlay.Border ?? bas.Border,
            SegmentBorder = overlay.SegmentBorder ?? bas.SegmentBorder,
            FontSize = overlay.FontSize ?? bas.FontSize,
            ClipOverflow = overlay.ClipOverflow ?? bas.ClipOverflow,
            CellMaxLines = overlay.CellMaxLines ?? bas.CellMaxLines,
            RowHeightMm = overlay.RowHeightMm ?? bas.RowHeightMm,
            SplitAtMm = overlay.SplitAtMm ?? bas.SplitAtMm,
            ColumnWidths = overlay.ColumnWidths ?? bas.ColumnWidths,
            BandWeights = overlay.BandWeights ?? bas.BandWeights,
            HeaderHeightMm = overlay.HeaderHeightMm ?? bas.HeaderHeightMm,
            HeaderAlign = overlay.HeaderAlign ?? bas.HeaderAlign,
            HeaderPaddingMm = overlay.HeaderPaddingMm ?? bas.HeaderPaddingMm,
            ContentMode = overlay.ContentMode ?? bas.ContentMode,
            ParagraphFrom = overlay.ParagraphFrom ?? bas.ParagraphFrom,
            ParagraphCount = overlay.ParagraphCount ?? bas.ParagraphCount,
            RowFrom = overlay.RowFrom ?? bas.RowFrom,
            RowCount = overlay.RowCount ?? bas.RowCount,
            VAlign = overlay.VAlign ?? bas.VAlign,
            FlowParagraphs = overlay.FlowParagraphs ?? bas.FlowParagraphs,
            Style = overlay.Style ?? bas.Style,
            ColumnWidthsMm = overlay.ColumnWidthsMm ?? bas.ColumnWidthsMm,
            HeaderStyle = overlay.HeaderStyle ?? bas.HeaderStyle,
            RowsFromBind = overlay.RowsFromBind ?? bas.RowsFromBind,
            PadLeftPt = overlay.PadLeftPt ?? bas.PadLeftPt,
            FitFullHeight = overlay.FitFullHeight ?? bas.FitFullHeight,
            WrapReserveBind = overlay.WrapReserveBind ?? bas.WrapReserveBind,
            Balance = overlay.Balance ?? bas.Balance,
            Spacer = overlay.Spacer ?? bas.Spacer,
            BudgetSlackMm = overlay.BudgetSlackMm ?? bas.BudgetSlackMm,
            BorderBottom = overlay.BorderBottom ?? bas.BorderBottom,
            RowBorders = overlay.RowBorders ?? bas.RowBorders,
            CellVAlign = overlay.CellVAlign ?? bas.CellVAlign,
            TextVAlign = overlay.TextVAlign ?? bas.TextVAlign,
            PadRightPt = overlay.PadRightPt ?? bas.PadRightPt,
            PadTopPt = overlay.PadTopPt ?? bas.PadTopPt,
            Grow = overlay.Grow ?? bas.Grow,
            EllipsisByDesign = overlay.EllipsisByDesign ?? bas.EllipsisByDesign,
        };
    }

    public static bool IsClipOverflow(HprpChrome? chrome) => chrome?.ClipOverflow == true;

    /// <summary>0 = no extra line cap (clip to the slot when <see cref="IsClipOverflow"/> is on).</summary>
    public static int ResolveCellMaxLines(HprpChrome? chrome) =>
        chrome?.CellMaxLines is > 0 and <= 20 ? chrome.CellMaxLines.Value : 0;
}
