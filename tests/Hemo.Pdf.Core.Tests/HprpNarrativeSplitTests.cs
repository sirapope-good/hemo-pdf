using System.Text.Json;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Rendering;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// Phase 5: designer narrative with <c>chrome.flowParagraphs</c> continues on the next page at
/// paragraph boundaries instead of dropping what does not fit (clinical-08/09 consent).
/// </summary>
public class HprpNarrativeSplitTests
{
    private const string LongThai = "ข้าพเจ้าได้รับทราบเกี่ยวกับข้อบ่งชี้ในการรักษาโดยการฟอกเลือดด้วยเครื่องไตเทียมซึ่งเป็นกระบวนการที่ใช้ในการรักษาภาวะไตวาย ";

    public HprpNarrativeSplitTests()
    {
        NarrativeSplitMeasure.Register();
    }

    private static HprpPage Page() => new()
    {
        MarginMm = 8,
        SpacingMode = HprpSpacingModes.Custom,
        SpacingMm = 0,
        SpacingBelowMm = 0,
        SpacingBesideMm = 0,
    };

    private static HprpDesignerElement Header() => new()
    {
        Id = "hdr",
        Type = HprpDesignerElementTypes.Header,
        Band = HprpDesignerBands.Header,
        Box = new HprpDesignerBox { WMm = 194, HMm = 27 },
    };

    private static HprpDesignerElement Body(bool flow, int? count = null, float hMm = 190) => new()
    {
        Id = "body",
        Type = HprpDesignerElementTypes.Narrative,
        Band = HprpDesignerBands.Content,
        Place = "below",
        BindParagraphs = "$.bodyParagraphs",
        Box = new HprpDesignerBox { WMm = 194, HMm = hMm },
        Chrome = new HprpChrome { Border = "none", FontSize = 11, RowHeightMm = 2.2f, FlowParagraphs = flow ? true : null, ParagraphCount = count },
    };

    private static HprpDesignerElement Closing() => new()
    {
        Id = "closing",
        Type = HprpDesignerElementTypes.Dense,
        Band = HprpDesignerBands.Content,
        Place = "below",
        Box = new HprpDesignerBox { WMm = 194, HMm = 92 },
        Chrome = new HprpChrome { VAlign = "bottom" },
    };

    private static JsonElement Data(int paragraphs, int repeat)
    {
        var list = Enumerable.Range(1, paragraphs)
            .Select(i => new { text = $"{i}. " + string.Concat(Enumerable.Repeat(LongThai, repeat)), sub = false });
        return JsonSerializer.SerializeToElement(new { bodyParagraphs = list });
    }

    private static HprpDesignerFlowResult Flow(JsonElement data, params HprpDesignerElement[] content) =>
        HprpDesignerFlow.ReflowDetailed(
            Page(),
            new[] { Header() }.Concat(content).ToArray(),
            contentWidthMm: 194,
            pageHeightMm: 297,
            marginTopMm: 8,
            marginBottomMm: 8,
            marginLeftMm: 8,
            data: data);

    [Fact]
    public void FlowNarrative_SplitsAcrossPages_CoveringEveryParagraphOnce()
    {
        var data = Data(paragraphs: 30, repeat: 3);
        var flow = Flow(data, Body(flow: true), Closing());

        Assert.True(flow.PageCount >= 3, $"expected >= 3 pages, got {flow.PageCount}");
        var next = 0;
        foreach (var page in flow.Pages)
        {
            var bottom = flow.GuideTopMm + flow.HeaderHeightMm + flow.ContentFlowHeightMm;
            foreach (var e in page.Elements.Where(e => e.Id == "body"))
            {
                Assert.Equal(next, e.Chrome!.ParagraphFrom ?? 0);
                var window = HprpNarrativeParagraphs.Resolve(e, data);
                Assert.NotEmpty(window);
                next += window.Count;
                Assert.True(e.Box.YMm + e.Box.HMm <= bottom + 0.05f, "flowed box crosses the content bottom");
                // The flowed box is tall enough for its own window (composer will not clamp).
                var need = HprpNarrativeSplit.NaturalHeight(HprpNarrativeSplit.MeasureParagraphs(e, window, e.Box.WMm), 2.2f);
                Assert.True(need <= e.Box.HMm + 0.05f, $"window from {e.Chrome.ParagraphFrom} needs {need:F1} mm, box {e.Box.HMm:F1} mm");
            }
        }

        Assert.Equal(30, next);
        var closing = flow.Pages.SelectMany(p => p.Elements).Count(e => e.Id == "closing");
        Assert.Equal(1, closing);
    }

    [Fact]
    public void FlowNarrative_ThatFits_StaysOneBox_AtLeastBoxHeight()
    {
        var data = Data(paragraphs: 2, repeat: 1);
        var flow = Flow(data, Body(flow: true, hMm: 120));

        Assert.Equal(1, flow.PageCount);
        var body = Assert.Single(flow.Pages[0].Elements, e => e.Id == "body");
        Assert.Null(body.Chrome!.ParagraphCount);
        Assert.InRange(body.Box.HMm, 119.9f, 120.1f);
    }

    [Fact]
    public void NonFlowNarrative_KeepsFixedBox_NoContinuation()
    {
        var data = Data(paragraphs: 30, repeat: 3);
        var flow = Flow(data, Body(flow: false));

        Assert.Equal(1, flow.PageCount);
        var body = Assert.Single(flow.Pages.SelectMany(p => p.Elements), e => e.Id == "body");
        Assert.InRange(body.Box.HMm, 189.9f, 190.1f);
    }

    [Fact]
    public void FlowNarrative_KeepsAuthorParagraphCountAcrossSplit()
    {
        var data = Data(paragraphs: 30, repeat: 3);
        var flow = Flow(data, Body(flow: true, count: 20));

        var windows = flow.Pages.SelectMany(p => p.Elements).Where(e => e.Id == "body").ToList();
        Assert.True(windows.Count >= 2);
        Assert.Equal(20, windows.Sum(e => HprpNarrativeParagraphs.Resolve(e, data).Count));
    }

    [Fact]
    public void Fit_FirstParagraphTooTall_OnUsedPage_MovesWholeBlock()
    {
        var data = Data(paragraphs: 3, repeat: 4);
        var (fitted, leftover) = HprpNarrativeSplit.Fit(Body(flow: true, hMm: 10), data, remainingMm: 12f, widthMm: 194f, pageEmpty: false);

        Assert.Null(leftover);
        Assert.True(fitted.Box.HMm > 12f, "block must not shrink into a slot it cannot fill; caller moves it to the next page");
    }

    [Fact]
    public void Fit_FirstParagraphTooTall_OnEmptyPage_TakesPage_RestContinues()
    {
        var data = Data(paragraphs: 3, repeat: 4);
        var (fitted, leftover) = HprpNarrativeSplit.Fit(Body(flow: true, hMm: 10), data, remainingMm: 12f, widthMm: 194f, pageEmpty: true);

        Assert.Equal(1, fitted.Chrome!.ParagraphCount);
        Assert.InRange(fitted.Box.HMm, 11.9f, 12.1f);
        Assert.NotNull(leftover);
        Assert.Equal(1, leftover!.Chrome!.ParagraphFrom);
    }

    [Theory]
    [InlineData("clinical-08-consent-th")]
    [InlineData("clinical-09-consent-en")]
    public void ShippedConsentLayouts_UseOneFlowingBody(string templateId)
    {
        var path = Path.Combine(HprpTestAssets.TemplatesRoot(), "reports", templateId, "layout.json");
        var layout = JsonSerializer.Deserialize<HprpLayout>(File.ReadAllText(path), HprpJson.Options)!;
        var narratives = layout.Elements!.Where(e => e.Type == HprpDesignerElementTypes.Narrative).ToList();
        var body = Assert.Single(narratives);
        Assert.True(body.Chrome?.FlowParagraphs);
        Assert.Null(body.Chrome?.ParagraphCount);
    }

    [Fact]
    public void Chrome_FlowParagraphs_RoundTripsJson_AndWindowCopyKeepsFields()
    {
        var chrome = JsonSerializer.Deserialize<HprpChrome>("""{"border":"thin","fontSize":10.5,"rowHeightMm":2,"flowParagraphs":true,"vAlign":"top"}""", HprpJson.Options)!;
        Assert.True(chrome.FlowParagraphs);
        var copy = chrome.WithParagraphWindow(4, 3);
        Assert.Equal(4, copy.ParagraphFrom);
        Assert.Equal(3, copy.ParagraphCount);
        Assert.Equal("thin", copy.Border);
        Assert.Equal(10.5f, copy.FontSize);
        Assert.True(copy.FlowParagraphs);
        Assert.Equal("top", copy.VAlign);
        Assert.Contains("\"flowParagraphs\":true", JsonSerializer.Serialize(copy, HprpJson.Options));
    }
}
