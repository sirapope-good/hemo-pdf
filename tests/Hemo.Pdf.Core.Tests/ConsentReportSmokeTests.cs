using System.Text.Json;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Context;
using Hemo.Pdf.Core.Models;
using Hemo.Pdf.Core.Models.Clinical;
using Hemo.Pdf.Layouts.Clinical.Clinical08_Consent;
using Hemo.Pdf.Rendering;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Core.Tests;

public class ConsentReportSmokeTests
{
    static ConsentReportSmokeTests()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    [Fact]
    public async Task DataProvider_BuildsThaiUrHeaderWithoutDateHdNo()
    {
        var model = await LoadAsync(ClinicalReportCatalog.ConsentTh);
        var vm = Assert.IsType<ConsentReportViewModel>(model);

        Assert.Equal("th", vm.Language);
        Assert.Equal("Treatment", vm.Type);
        Assert.Equal("เดรโก มัลฟอย", vm.Header.Patient.Name);
        Assert.Equal("184706", vm.Header.Patient.Hn);
        Assert.False(vm.Header.LayoutContext.ReportSettings.ShowDateAndHdNo);
        Assert.False(vm.Header.LayoutContext.ReportSettings.ShowHdPerWeek);
        Assert.Equal(20, vm.BodyParagraphs.Count);
        Assert.Contains(vm.BodyParagraphs, p => p.Text.StartsWith("2.12", StringComparison.Ordinal));
        Assert.Contains(vm.BodyParagraphs, p => p.Text.StartsWith("3.", StringComparison.Ordinal));
        Assert.Equal("center", vm.BodyParagraphs[^1].Align, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DataProvider_EnglishBodyIncludesEpoClause()
    {
        var model = await LoadAsync(ClinicalReportCatalog.ConsentEn);
        var vm = Assert.IsType<ConsentReportViewModel>(model);

        Assert.Equal("en", vm.Language);
        Assert.Equal(21, vm.BodyParagraphs.Count);
        Assert.Contains(vm.BodyParagraphs, p => p.Text.StartsWith("2.12", StringComparison.Ordinal));
        Assert.Contains(vm.BodyParagraphs, p => p.Text.Contains("Erythropoietin", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ClinicalReportCatalog.ConsentTh)]
    [InlineData(ClinicalReportCatalog.ConsentEn)]
    public async Task Render_ProducesPdfBytes(string templateId)
    {
        var renderer = new ConsentReportRenderer(
            new ConsentReportDataProvider(),
            new ConsentReportComposer(),
            new QuestPdfRenderer());

        var context = new PdfReportContext
        {
            ReportTemplateId = templateId,
            TenantCode = "local",
            Metadata = new ReportMetadata { Title = "Treatment Consent" },
            Data = Sample(templateId),
        };

        var bytes = await renderer.RenderReportAsync(context, CancellationToken.None);

        Assert.True(bytes.Length > 100);
        Assert.Equal((byte)'%', bytes[0]);
        Assert.Equal((byte)'P', bytes[1]);
        Assert.Equal((byte)'D', bytes[2]);
        Assert.Equal((byte)'F', bytes[3]);
    }

    private static Task<object> LoadAsync(string templateId)
    {
        var provider = new ConsentReportDataProvider();
        var context = new PdfReportContext
        {
            ReportTemplateId = templateId,
            TenantCode = "local",
            Metadata = new ReportMetadata { Title = "Treatment Consent" },
            Data = Sample(templateId),
        };
        return provider.GetDataAsync(context, CancellationToken.None);
    }

    private static JsonElement Sample(string templateId)
    {
        var sample = HprpStudioSamplePayloads.TryLoad(HprpTestAssets.TemplatesRoot(), templateId);
        Assert.NotNull(sample);
        return sample.Value.Clone();
    }
}
