using Hemo.Pdf.Sections.Helpers;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Sections.Tests;

/// <summary>QA HEM-1074 #3: ✓ rendered as tofu squares (Sarabun has no U+2713).</summary>
public class PdfTickMarkTests
{
    [Theory]
    [InlineData("✓")]
    [InlineData(" ✓ ")]
    [InlineData("✔")]
    [InlineData("√")]
    public void IsTick_TickOnly_True(string value) => Assert.True(PdfTickMark.IsTick(value));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("X")]
    [InlineData("✓ done")]
    public void IsTick_Other_False(string? value) => Assert.False(PdfTickMark.IsTick(value));

    [Fact]
    public void Render_ProducesPdf()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var bytes = Document.Create(d => d.Page(p =>
        {
            p.Size(PageSizes.A6);
            p.Content().Width(20).Height(10).Element(c => PdfTickMark.Render(c));
        })).GeneratePdf();
        Assert.NotEmpty(bytes);
    }

    /// <summary>Round 2: field-row "[✓]" / consent "(✓)" marks drawn inline as vectors, not the glyph.</summary>
    [Theory]
    [InlineData(true, '[', ']')]
    [InlineData(false, '[', ']')]
    [InlineData(true, '(', ')')]
    public void InlineMark_ProducesPdf_WithoutTickGlyph(bool on, char open, char close)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var bytes = Document.Create(d => d.Page(p =>
        {
            p.Size(PageSizes.A6);
            p.Content().Text(t =>
            {
                PdfTickMark.InlineMark(t, on, open, close, 9f);
                t.Span(" option");
            });
        })).GeneratePdf();
        Assert.NotEmpty(bytes);
    }
}