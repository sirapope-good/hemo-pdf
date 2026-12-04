using Hemo.Pdf.Core.Context;
using Hemo.Pdf.Core.Formatting;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Layouts.Header;
using Hemo.Pdf.Core.Models.Preview;
using Hemo.Pdf.Core.Rendering;
using Hemo.Pdf.Layouts.Designer;
using Hemo.Pdf.Rendering;
using Hemo.Pdf.Sections.Helpers;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Core.Tests;

/// <summary>Phase 4.6 (M2/S7/S8): overflow-safe cells, clamp reporting, Thai word breaks.</summary>
public class OverflowSafetyTests
{
    private const string Long = "Patient reported dyspnea after dialysis; physician adjusted dose and scheduled follow-up next week";

    static OverflowSafetyTests()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        FontRegistration.EnsureRegistered();
    }

    [Fact]
    public void FitSlot_LinesThatFit_UsesQuestPdfLineHeight()
    {
        // 6.5 mm = 18.4 pt; Sarabun 9 pt line = 11.7 pt -> 1 line; 3 lines need 35.1 pt.
        Assert.Equal(1, FitSlot.FromMm(6.5f, 9f).LinesThatFit);
        Assert.Equal(3, new FitSlot(35.2f, 9f).LinesThatFit);
        Assert.Equal(0, new FitSlot(5f, 9f).LinesThatFit);
        Assert.Equal(2, new FitSlot(15f, 7.5f, LineHeight: 1f).LinesThatFit);
    }

    [Fact]
    public void TextWidthEstimator_WrapsLongTextAndKeepsShortTextOnOneLine()
    {
        Assert.Equal(1, TextWidthEstimator.EstimateLines("Eprex", 60f, 9f));
        Assert.True(TextWidthEstimator.EstimateLines(Long, 60f, 9f) > 3);
        Assert.Equal(2, TextWidthEstimator.EstimateLines("a\nb", 60f, 9f));
    }

    [Fact]
    public void DataGrid_LongCells_RenderEveryRow_AndReportEachClamp()
    {
        var rows = Enumerable.Range(1, 12)
            .Select(i => (IReadOnlyList<string>)new[] { i.ToString(), i % 3 == 0 ? $"{Long}; {Long}; {Long}" : "ok" })
            .ToList();
        var grid = new DataGridReportBlock { Columns = ["#", "Note"], ColumnWeights = [1, 3], Rows = rows };

        using var warnings = RenderWarnings.Begin();
        var pdf = Render(c => DesignerDataGridComposer.Compose(c, grid, null, Context(), "grid", 6.5f * 13, 120f));

        Assert.True(pdf.Length > 100);
        var clamped = warnings.Items.Where(w => w.Kind == RenderWarnings.KindTextClamped).ToList();
        Assert.Equal(["3", "6", "9", "12"], clamped.Select(w => w.Row!).ToArray());
        Assert.All(clamped, w => Assert.Equal("Note", w.Column));
    }

    [Fact]
    public void DataGrid_MoreRowsThanBox_ReportsHiddenRows()
    {
        var rows = Enumerable.Range(1, 20).Select(i => (IReadOnlyList<string>)new[] { i.ToString() }).ToList();
        var grid = new DataGridReportBlock { Columns = ["#"], Rows = rows };

        using var warnings = RenderWarnings.Begin();
        Render(c => DesignerDataGridComposer.Compose(c, grid, null, Context(), "grid", 6.5f * 6, 60f));

        var hidden = Assert.Single(warnings.Items, w => w.Kind == RenderWarnings.KindRowsHidden);
        Assert.Equal("5-20", hidden.Row);
    }

    [Fact]
    public void Narrative_TallerThanBox_ClampsAndReportsHiddenParagraphs()
    {
        var element = new HprpDesignerElement
        {
            Id = "consent",
            Type = HprpDesignerElementTypes.Narrative,
            Box = new HprpDesignerBox { WMm = 120, HMm = 40 },
            Paragraphs = Enumerable.Range(1, 10).Select(i => new HprpNarrativeParagraph { Text = $"{i}. {Long}" }).ToList(),
        };

        using var warnings = RenderWarnings.Begin();
        var pdf = Render(c => c.Width(120, Unit.Millimetre).Height(40, Unit.Millimetre).Element(b => ConfigurableNarrativeComposer.Compose(b, element, null)));

        Assert.True(pdf.Length > 100);
        var hidden = Assert.Single(warnings.Items, w => w.Kind == RenderWarnings.KindRowsHidden);
        Assert.Equal("consent", hidden.Element);
        Assert.EndsWith("-10", hidden.Row);
    }

    [Fact]
    public void Narrative_ThatFits_ReportsNothing()
    {
        var element = new HprpDesignerElement
        {
            Id = "consent",
            Type = HprpDesignerElementTypes.Narrative,
            Box = new HprpDesignerBox { WMm = 120, HMm = 80 },
            Paragraphs = [new HprpNarrativeParagraph { Text = "Short paragraph" }],
        };

        using var warnings = RenderWarnings.Begin();
        Render(c => c.Width(120, Unit.Millimetre).Height(80, Unit.Millimetre).Element(b => ConfigurableNarrativeComposer.Compose(b, element, null)));
        Assert.Empty(warnings.Items);
    }

    [Fact]
    public void RenderWarnings_DedupesAndIsNoOpOutsideScope()
    {
        RenderWarnings.Report(RenderWarnings.KindTextClamped, new RenderSite("x"), "ignored");
        using var scope = RenderWarnings.Begin();
        RenderWarnings.Report(RenderWarnings.KindTextClamped, new RenderSite("g", "c", "1"), "a");
        RenderWarnings.Report(RenderWarnings.KindTextClamped, new RenderSite("g", "c", "1"), "a");
        RenderWarnings.Report(RenderWarnings.KindTextClamped, new RenderSite("g", "c", "2"), "a");
        Assert.Equal(2, scope.Items.Count);
    }

    [Fact]
    public void ThaiLineBreaks_InsertsZeroWidthSpacesBetweenWords_WhenIcuIsAvailable()
    {
        const string text = "ผู้ป่วยมีอาการเหนื่อยหอบ HN 123";
        var result = ThaiLineBreaks.Segment(text);
        Assert.Equal(text, result.Replace("\u200B", "", StringComparison.Ordinal));
        Assert.Equal("abc", ThaiLineBreaks.Segment("abc"));
        if (!ThaiLineBreaks.IsAvailable)
            return; // host without ICU: segmentation is a documented no-op
        var shown = result.Replace("\u200B", "|", StringComparison.Ordinal);
        Assert.True(result.Contains("อาการ\u200Bเหนื่อย", StringComparison.Ordinal), shown);
        Assert.False(result.Contains("อา\u200Bการ", StringComparison.Ordinal), shown);
    }

    private static PdfReportContext Context() => new() { ReportTemplateId = "t", TenantCode = "local" };

    private static byte[] Render(Action<IContainer> body) =>
        Document.Create(d => d.Page(p =>
        {
            p.Size(PageSizes.A4);
            p.Margin(10);
            p.Content().Element(body);
        })).GeneratePdf();
}
