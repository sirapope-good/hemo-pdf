using System.Text.Json;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Context;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Core.Models;
using Hemo.Pdf.Layouts.Clinical.Clinical08_Consent;
using Hemo.Pdf.Rendering;
using Microsoft.Extensions.Options;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Core.Tests;

public class Clinical08ConsentDesignerParityTests
{
    static Clinical08ConsentDesignerParityTests()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    [Theory]
    [InlineData(ClinicalReportCatalog.ConsentTh)]
    [InlineData(ClinicalReportCatalog.ConsentEn)]
    public async Task ConsentDesignerPackage_ValidatesAndRendersPdf(string templateId)
    {
        var templatesRoot = HprpTestAssets.TemplatesRoot();
        var package = LoadConsentPackage(templatesRoot, templateId);

        var validation = HprpValidator.Validate(package);
        Assert.True(validation.IsValid, string.Join("; ", validation.Errors));
        Assert.Equal(HprpLayoutModes.Designer, package.Manifest.LayoutMode);
        Assert.Contains(
            package.Layout.Elements,
            e => string.Equals(e.Type, HprpDesignerElementTypes.Header, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(
            2,
            package.Layout.Elements.Count(e =>
                string.Equals(e.Type, HprpDesignerElementTypes.Narrative, StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(
            package.Layout.Elements,
            e => string.Equals(e.Type, HprpDesignerElementTypes.Narrative, StringComparison.OrdinalIgnoreCase)
                && e.Chrome?.ParagraphCount == 16);
        Assert.Contains(
            package.Layout.Elements,
            e => string.Equals(e.Type, HprpDesignerElementTypes.Narrative, StringComparison.OrdinalIgnoreCase)
                && e.Chrome?.ParagraphFrom == 16);
        Assert.Contains(
            package.Layout.Elements,
            e => string.Equals(e.Type, HprpDesignerElementTypes.PageOf, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            package.Layout.Elements,
            e => string.Equals(e.Type, HprpDesignerElementTypes.Dense, StringComparison.OrdinalIgnoreCase)
                && string.Equals(e.Widget, HprpWidgetIds.ClinicalConsentNarrative, StringComparison.OrdinalIgnoreCase)
                && string.Equals(e.Chrome?.ContentMode, "intro", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            package.Layout.Elements,
            e => string.Equals(e.Type, HprpDesignerElementTypes.Dense, StringComparison.OrdinalIgnoreCase)
                && string.Equals(e.Chrome?.ContentMode, "closing", StringComparison.OrdinalIgnoreCase)
                && HprpChrome.IsSnapBottom(e.Chrome));
        Assert.Equal("thin", package.Layout.Page.ContentBorder, StringComparer.OrdinalIgnoreCase);

        var sample = HprpStudioSamplePayloads.TryLoad(templatesRoot, templateId);
        Assert.NotNull(sample);
        var expectedTitle = templateId == ClinicalReportCatalog.ConsentTh
            ? "หนังสือแสดงความยินยอม"
            : "Consent Form";
        Assert.Equal(expectedTitle, sample.Value.GetProperty("title").GetString());
        var hdr = Assert.Single(package.Layout.Elements, e => e.Id == "hdr");
        if (templateId == ClinicalReportCatalog.ConsentTh)
            Assert.Equal(13f, hdr.Chrome?.FontSize);
        Assert.True(sample.Value.TryGetProperty("bodyParagraphs", out var bodyEl));
        Assert.True(bodyEl.GetArrayLength() >= 20);

        var canvas = DesignerCanvasViewModel.FromPackage(package, sample);
        Assert.True(
            canvas.PageCount >= 2,
            $"{templateId} must span at least 2 pages, got {canvas.PageCount} (flowH={canvas.ContentFlowHeightMm}mm).");
        var lastPage = canvas.Pages[^1];
        var closing = Assert.Single(lastPage.Elements, e => e.Id == "consent-closing");
        var contentBottom = canvas.GuideTopMm + canvas.HeaderHeightMm + canvas.ContentFlowHeightMm;
        Assert.InRange(closing.Box.YMm + closing.Box.HMm, contentBottom - 0.6f, contentBottom + 0.6f);

        var options = Options.Create(new HprpTemplateOptions
        {
            RootPath = templatesRoot,
            PackagesRootPath = Path.Combine(templatesRoot, "_no-packages"),
        });
        var store = new FileHprpTemplateStore(options);
        var presetStore = new HprpTablePresetStore(options);
        var presets = new HprpTablePresetCatalog(presetStore);
        var headerStore = new HprpHeaderPresetStore(options);
        var headers = new HprpHeaderPresetCatalog(headerStore);

        var renderer = new ConsentReportRenderer(
            new ConsentReportDataProvider(),
            new ConsentReportComposer(store, presets, headers),
            new QuestPdfRenderer());

        var context = new PdfReportContext
        {
            ReportTemplateId = templateId,
            TenantCode = "local",
            Metadata = new ReportMetadata { Title = package.Manifest.DisplayName },
            Data = sample.Value.Clone(),
            LayoutPackage = package,
        };

        var bytes = await renderer.RenderReportAsync(context, CancellationToken.None);
        Assert.True(bytes.Length > 500);
        Assert.Equal((byte)'%', bytes[0]);
    }

    [Theory]
    [InlineData(ClinicalReportCatalog.ConsentTh)]
    [InlineData(ClinicalReportCatalog.ConsentEn)]
    public async Task PackConsent_WritesPackageFile(string templateId)
    {
        var templatesRoot = HprpTestAssets.TemplatesRoot();
        var packages = HprpTestAssets.RepoPackagesRoot();

        Directory.CreateDirectory(packages);
        var options = Options.Create(new HprpTemplateOptions
        {
            RootPath = templatesRoot,
            PackagesRootPath = packages,
            PackagesWritePath = packages,
            EnableHprpStudioWrite = true,
        });
        var store = new FileHprpTemplateStore(options);
        var pack = new HprpPackService(options, store);
        var packed = await pack.PackTemplateIdAsync(templateId);
        Assert.Single(packed);
        Assert.True(File.Exists(packed[0].OutputPath));
        Assert.EndsWith($"{templateId}.hprp", packed[0].OutputPath, StringComparison.OrdinalIgnoreCase);
    }

    private static HprpPackage LoadConsentPackage(string templatesRoot, string templateId)
    {
        var dir = Path.Combine(templatesRoot, "reports", templateId);
        var labelsFile = File.Exists(Path.Combine(dir, "labels.th.json"))
            ? "labels.th.json"
            : "labels.en.json";
        var lang = labelsFile.Contains(".th.", StringComparison.Ordinal) ? "th" : "en";
        return new HprpPackage
        {
            Manifest = JsonSerializer.Deserialize<HprpManifest>(
                File.ReadAllText(Path.Combine(dir, HprpPackageReader.ManifestFileName)),
                HprpJson.Options)!,
            Layout = JsonSerializer.Deserialize<HprpLayout>(
                File.ReadAllText(Path.Combine(dir, HprpPackageReader.LayoutFileName)),
                HprpJson.Options)!,
            LabelsByLanguage = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                [lang] = JsonSerializer.Deserialize<Dictionary<string, string>>(
                    File.ReadAllText(Path.Combine(dir, labelsFile)),
                    HprpJson.Options)!,
            },
        };
    }
}

