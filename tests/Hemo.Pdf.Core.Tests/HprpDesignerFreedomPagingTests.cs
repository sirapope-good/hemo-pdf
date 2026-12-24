using System.Text.Json;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;

namespace Hemo.Pdf.Core.Tests;

/// <summary>QA HEM-1074 #2: SOAP progress note printed only the first 2 sessions of the month.</summary>
public class HprpDesignerFreedomPagingTests
{
    private static readonly HprpTablePreset SoapPreset = new()
    {
        Id = "soap",
        RowMode = HprpTableRowModes.Freedom,
        FreedomRowCount = 2,
        Columns =
        [
            new HprpTableColumnDef { Id = "date" },
            new HprpTableColumnDef { Id = "order" },
        ],
    };

    private static HprpDesignerElement SoapElement() => new()
    {
        Id = "soap",
        Type = HprpDesignerElementTypes.ConfigTable,
        PresetId = "soap",
        Box = new HprpDesignerBox { WMm = 206, HMm = 255 },
        Bindings =
        [
            new HprpTableBinding { Path = "sessions[].dateLabel", Column = "date", Context = HprpTableBindingContexts.FreedomRow },
            new HprpTableBinding { Path = "sessions[].order", Column = "order", Context = HprpTableBindingContexts.FreedomRow },
        ],
    };

    private static JsonElement Sessions(int n) => JsonSerializer.SerializeToElement(new
    {
        sessions = Enumerable.Range(1, n).Select(i => new { dateLabel = $"{i:00}/12/2026", order = $"o{i}" }).ToArray(),
    });

    private static Dictionary<string, HprpTablePreset> Presets() =>
        new(StringComparer.OrdinalIgnoreCase) { ["soap"] = SoapPreset };

    [Fact]
    public void Expand_MoreItemsThanSlots_WindowsPerPage()
    {
        var expanded = HprpDesignerFreedomPaging.Expand([SoapElement()], Presets(), Sessions(5));

        Assert.Equal(3, expanded.Count);
        Assert.Equal([0, 2, 4], expanded.Select(e => e.Chrome!.RowFrom!.Value));
        Assert.All(expanded, e => Assert.Equal(2, e.Chrome!.RowCount));
    }

    [Fact]
    public void Expand_FitsInSlots_Unchanged()
    {
        var elements = new[] { SoapElement() };
        var expanded = HprpDesignerFreedomPaging.Expand(elements, Presets(), Sessions(2));
        Assert.Same(elements, expanded);
    }

    [Fact]
    public void LayoutEngine_RowOffset_ReadsLaterItems()
    {
        var resolved = HprpTablePresetResolver.Resolve(SoapPreset);
        var model = HprpTableLayoutEngine.Build(
            resolved,
            SoapElement().Bindings,
            new Dictionary<string, string>(),
            Sessions(5),
            255f,
            rowOffset: 4);

        Assert.Equal(2, model.Rows.Count);
        Assert.Equal(4, model.Rows[0].SlotIndex);
        Assert.Equal("05/12/2026", model.Rows[0].Cells[0].Text);
        Assert.Equal(" ", model.Rows[1].Cells[0].Text);
    }

    [Fact]
    public void Flow_EightSessions_FourPages()
    {
        var header = new HprpDesignerElement
        {
            Id = "hdr",
            Type = HprpDesignerElementTypes.Header,
            Band = "header",
            Box = new HprpDesignerBox { WMm = 206, HMm = 27 },
        };
        var elements = HprpDesignerFreedomPaging.Expand([header, SoapElement()], Presets(), Sessions(8));
        var flow = HprpDesignerFlow.ReflowDetailed(null, elements, 206f, 297f, 2f, 2f);

        Assert.Equal(4, flow.PageCount);
        Assert.All(flow.Pages, p => Assert.Contains(p.Elements, e => e.Id == "hdr"));
    }
}