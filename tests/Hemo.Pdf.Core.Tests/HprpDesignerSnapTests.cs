using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;

namespace Hemo.Pdf.Core.Tests;

public class HprpDesignerSnapTests
{
    [Fact]
    public void VAlignBottom_PushesBlockToContentBandFloor()
    {
        var page = new HprpPage
        {
            MarginMm = 8,
            SpacingMode = HprpSpacingModes.Custom,
            SpacingMm = 0,
            SpacingBelowMm = 0,
            SpacingBesideMm = 0,
        };

        var elements = new[]
        {
            new HprpDesignerElement
            {
                Id = "hdr",
                Type = HprpDesignerElementTypes.Header,
                Band = HprpDesignerBands.Header,
                Box = new HprpDesignerBox { WMm = 194, HMm = 27 },
            },
            new HprpDesignerElement
            {
                Id = "copy",
                Type = HprpDesignerElementTypes.Narrative,
                Band = HprpDesignerBands.Content,
                Place = "below",
                Box = new HprpDesignerBox { WMm = 194, HMm = 40 },
            },
            new HprpDesignerElement
            {
                Id = "sign",
                Type = HprpDesignerElementTypes.Dense,
                Band = HprpDesignerBands.Content,
                Place = "below",
                Box = new HprpDesignerBox { WMm = 194, HMm = 50 },
                Chrome = new HprpChrome { VAlign = "bottom" },
            },
        };

        var flow = HprpDesignerFlow.ReflowDetailed(
            page,
            elements,
            contentWidthMm: 194,
            pageHeightMm: 297,
            marginTopMm: 8,
            marginBottomMm: 8,
            marginLeftMm: 8);

        Assert.Equal(1, flow.PageCount);
        var sign = Assert.Single(flow.Pages[0].Elements, e => e.Id == "sign");
        var contentBottom = flow.GuideTopMm + flow.HeaderHeightMm + flow.ContentFlowHeightMm;
        Assert.InRange(sign.Box.YMm + sign.Box.HMm, contentBottom - 0.6f, contentBottom + 0.6f);

        var copy = Assert.Single(flow.Pages[0].Elements, e => e.Id == "copy");
        Assert.True(copy.Box.YMm + copy.Box.HMm <= sign.Box.YMm + 0.01f);
    }
}
