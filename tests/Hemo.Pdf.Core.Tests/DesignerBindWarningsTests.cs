using System.Text.Json;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Header;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Core.Rendering;
using Hemo.Pdf.Layouts.Designer;

namespace Hemo.Pdf.Core.Tests;

/// <summary>Review fix 2: binds that are not in the data are render warnings, not silent blanks.</summary>
public class DesignerBindWarningsTests
{
    private static JsonElement Data(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void FieldRow_MissingPath_IsReported_PresentAndNullAreNot()
    {
        var element = new HprpDesignerElement
        {
            Id = "address",
            Type = HprpDesignerElementTypes.FieldRow,
            Segments =
            [
                new HprpFieldRowSegment { Label = "addr", Bind = "$.demographics.address" },
                new HprpFieldRowSegment { Label = "phone", Bind = "$.demographics.telephon" },
                new HprpFieldRowSegment { Label = "note", Bind = "demographics.note" },
                new HprpFieldRowSegment { Label = "nick", Bind = "demographics.nick" },
            ],
        };

        using var warnings = RenderWarnings.Begin();
        DesignerBindWarnings.Report(element, Data("""{"demographics":{"address":"x","note":null}}"""));

        var items = warnings.Items.Where(w => w.Kind == RenderWarnings.KindBindMissing).ToList();
        Assert.Equal(["$.demographics.telephon", "demographics.nick"], items.Select(w => w.Text!).ToArray());
        Assert.All(items, w => Assert.Equal("address", w.Element));
        Assert.Equal("segments[1] phone", items[0].Column);
    }

    [Fact]
    public void BoxText_ItemsAndGridBinds_AreChecked()
    {
        var element = new HprpDesignerElement
        {
            Id = "box",
            Type = HprpDesignerElementTypes.BoxText,
            Bind = "$.title",
            Items = [new HprpBoxTextItem { Label = "a", Bind = "$.a", Bind2 = "$.b" }],
            BindRows = "$.rowz",
        };

        using var warnings = RenderWarnings.Begin();
        DesignerBindWarnings.Report(element, Data("""{"title":"t","a":1}"""));

        Assert.Equal(["$.b", "$.rowz"], warnings.Items.Select(w => w.Text!).OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Header_MetaAndBottomBinds_AreChecked_ForTheActiveBottomMode()
    {
        var preset = new HprpHeaderPreset
        {
            Id = "h",
            Columns = [new HprpHeaderBandColumn { Kind = HprpHeaderColumnKinds.Title, Bind = "$.noTitle" }],
            MetaLines =
            [
                new HprpHeaderFieldLine { Id = "name", Label = "Name", Bind = "$.header.patient.name" },
                new HprpHeaderFieldLine { Id = "hn", Label = "HN", Bind = "$.header.patient.hnn" },
            ],
            BottomFields = [new HprpHeaderFieldLine { Id = "dx", Label = "Dx", Bind = "$.header.patient.dx" }],
        };
        var element = new HprpDesignerElement { Id = "hdr", Type = HprpDesignerElementTypes.Header };
        var data = Data("""{"header":{"patient":{"name":"n"}}}""");

        using (var warnings = RenderWarnings.Begin())
        {
            DesignerBindWarnings.Report(element, data, preset);
            Assert.Equal(["$.header.patient.dx", "$.header.patient.hnn"], warnings.Items.Select(w => w.Text!).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        }

        // bottomMode none: the bottom row is not printed, so its binds are not checked (title falls back, never checked).
        Assert.Equal(["$.header.patient.name", "$.header.patient.hnn"], HprpHeaderLayoutEngine.BoundPaths(preset, "none").Select(p => p.Bind).ToArray());
    }

    [Theory]
    [InlineData(new[] { "1", "1", "1" }, 3, false)]
    [InlineData(new[] { "3", "*" }, 6, false)]
    [InlineData(new[] { "2.2", "1.4", "1.4", "2", "2.2" }, 6, true)]
    [InlineData(new[] { "1", "1", "1", "1" }, 3, true)]
    public void ColumnWidths_Mismatch_IsReported_ExceptTheTwoTokenShorthand(string[] widths, int columns, bool expected)
    {
        var element = new HprpDesignerElement
        {
            Id = "grid",
            Type = HprpDesignerElementTypes.DataGrid,
            Chrome = new HprpChrome { ColumnWidths = widths },
        };

        using var warnings = RenderWarnings.Begin();
        DesignerBindWarnings.ReportColumnWidths(element, columns);

        Assert.Equal(expected, warnings.Items.Any(w => w.Kind == RenderWarnings.KindColumnWidthsMismatch));
    }

    [Fact]
    public void OutsideAPreviewScope_NothingIsCollectedOrThrown()
    {
        var element = new HprpDesignerElement { Id = "x", Type = HprpDesignerElementTypes.BoxText, Bind = "$.nope" };
        DesignerBindWarnings.Report(element, Data("{}"));
        DesignerBindWarnings.ReportMissingGrid(element);
        Assert.False(RenderWarnings.Active);
    }
}
