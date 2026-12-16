using System.Text.Json;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Core.Abstractions;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Context;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Models;
using Hemo.Pdf.Core.Models.Clinical;
using Hemo.Pdf.Layouts.Clinical;
using Hemo.Pdf.Layouts.Clinical.Clinical01_HctEpo;
using Hemo.Pdf.Rendering;
using Hemo.Pdf.Sections.Abstractions;
using Microsoft.Extensions.Options;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using UglyToad.PdfPig;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// Parity checks for production <c>clinical-01-hct-epo</c> designer layout
/// (former <c>-designer</c> sandbox pack was removed).
/// </summary>
[Collection(RepoPackagesCollection.Name)] // HEM-1074: touches repo packages/*.hprp
public class Clinical01DesignerParityTests
{
    static Clinical01DesignerParityTests()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    [Fact]
    public async Task Clinical01DesignerPackage_ValidatesAndRendersPdf()
    {
        var templatesRoot = HprpTestAssets.TemplatesRoot();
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
        var pack = new HprpPackService(options, store);
        var package = LoadClinical01Package(templatesRoot);

        var validation = pack.Validate(package);
        Assert.True(validation.IsValid, string.Join("; ", validation.Errors));

        var sample = HprpStudioSamplePayloads.TryLoad(templatesRoot, ClinicalReportCatalog.HctEpo);
        Assert.NotNull(sample);

        var renderer = CreateDesignerRenderer(store, presets, headers);
        var context = new PdfReportContext
        {
            ReportTemplateId = ClinicalReportCatalog.HctEpo,
            TenantCode = "local",
            Metadata = new ReportMetadata { Title = package.Manifest.DisplayName },
            Data = sample.Value.Clone(),
            LayoutPackage = package,
        };

        var bytes = await renderer.RenderReportAsync(context, CancellationToken.None);
        Assert.True(bytes.Length > 500);
        Assert.Equal((byte)'%', bytes[0]);
    }

    [Fact]
    public async Task DesignerVsComposition_PdfSizeWithinTolerance()
    {
        var templatesRoot = HprpTestAssets.TemplatesRoot();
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

        var sample = HprpStudioSamplePayloads.TryLoad(templatesRoot, ClinicalReportCatalog.HctEpo);
        Assert.NotNull(sample);
        var data = sample.Value.Clone();

        var compositionRenderer = new Clinical01HctEpoReportRenderer(
            new Clinical01HctEpoDataProvider(),
            new Clinical01HctEpoComposer(store, presets, headers),
            new QuestPdfRenderer());

        var compositionBytes = await compositionRenderer.RenderReportAsync(
            new PdfReportContext
            {
                ReportTemplateId = ClinicalReportCatalog.HctEpo,
                TenantCode = "local",
                Metadata = new ReportMetadata { Title = "Composition" },
                Data = data,
            },
            CancellationToken.None);

        var designerRenderer = CreateDesignerRenderer(store, presets, headers);
        var designerBytes = await designerRenderer.RenderReportAsync(
            new PdfReportContext
            {
                ReportTemplateId = ClinicalReportCatalog.HctEpo,
                TenantCode = "local",
                Metadata = new ReportMetadata { Title = "Designer" },
                Data = data,
                LayoutPackage = LoadClinical01Package(templatesRoot),
            },
            CancellationToken.None);

        var ratio = (double)designerBytes.Length / compositionBytes.Length;
        Assert.InRange(ratio, 0.75, 1.35);
    }


    [Fact]
    public async Task Designer_LongRemark_RendersAllTwelveMonthsOnOnePage()
    {
        var templatesRoot = HprpTestAssets.TemplatesRoot();
        RegisterRepoSarabunFonts(templatesRoot);
        var options = Options.Create(new HprpTemplateOptions
        {
            RootPath = templatesRoot,
            PackagesRootPath = Path.Combine(templatesRoot, "_no-packages"),
        });
        var store = new FileHprpTemplateStore(options);
        var presets = new HprpTablePresetCatalog(new HprpTablePresetStore(options));
        var headers = new HprpHeaderPresetCatalog(new HprpHeaderPresetStore(options));
        var package = LoadClinical01Package(templatesRoot);

        var data = JsonDocument.Parse("""
            {
              "title": "Hemodialysis Review Hct and EPO",
              "year": 2025,
              "header": {
                "patient": { "name": "Long Remark Patient", "hn": "6519635" },
                "unit": { "id": -1, "fullName": "Hogwarts Hospital Wing" },
                "layoutContext": { "reportSettings": { "showDateAndHdNo": false, "showHdPerWeek": true } }
              },
              "months": [
                { "monthIndex": 1, "monthLabel": "ม.ค.", "entries": [] },
                { "monthIndex": 2, "monthLabel": "ก.พ.", "entries": [] },
                { "monthIndex": 3, "monthLabel": "มี.ค.", "entries": [] },
                { "monthIndex": 4, "monthLabel": "เม.ย.", "entries": [] },
                { "monthIndex": 5, "monthLabel": "พ.ค.", "entries": [] },
                { "monthIndex": 6, "monthLabel": "มิ.ย.", "entries": [] },
                { "monthIndex": 7, "monthLabel": "ก.ค.", "entries": [] },
                { "monthIndex": 8, "monthLabel": "ส.ค.", "entries": [
                  {
                    "epoName": "Recormon 5000 unit",
                    "frequencyText": "1 dose within 1 session",
                    "injectionDate": "04/08/2025",
                    "remarks": "Hogwarts gen Recormon (with dialysis start 2025-08-04)"
                  }
                ]},
                { "monthIndex": 9, "monthLabel": "ก.ย.", "entries": [] },
                { "monthIndex": 10, "monthLabel": "ต.ค.", "entries": [] },
                { "monthIndex": 11, "monthLabel": "พ.ย.", "entries": [] },
                { "monthIndex": 12, "monthLabel": "ธ.ค.", "entries": [] }
              ]
            }
            """).RootElement.Clone();

        var renderer = CreateDesignerRenderer(store, presets, headers);
        var bytes = await renderer.RenderReportAsync(new PdfReportContext
        {
            ReportTemplateId = ClinicalReportCatalog.HctEpo,
            TenantCode = "local",
            Metadata = new ReportMetadata { Title = package.Manifest.DisplayName },
            Data = data,
            LayoutPackage = package,
        }, CancellationToken.None);

        Assert.True(bytes.Length > 500);
        using var doc = PdfDocument.Open(new MemoryStream(bytes));
        Assert.Equal(1, doc.NumberOfPages);
        var text = string.Join('\n', doc.GetPages().Select(page => page.Text));
        foreach (var label in HctEpoMonthLabels.ThaiShort)
            Assert.Contains(label, text);
        Assert.Contains("Recormon 5000 unit", text);
        Assert.Contains("04/08/2025", text);
        Assert.Contains("Hogwarts gen", text);
        // Widened remarks column should keep the date at the end of the note visible (2 lines).
        Assert.Contains("2025-08-04", text);
    }

    // Thai text extraction needs Sarabun embedded; CI/containers have no system Thai font.
    private static void RegisterRepoSarabunFonts(string templatesRoot)
    {
        string? fontsDir = null;
        foreach (var start in new[] { templatesRoot, AppContext.BaseDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null && fontsDir is null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "assets", "fonts", "sarabun");
                if (Directory.Exists(candidate) && Directory.EnumerateFiles(candidate, "Sarabun-*.ttf").Any())
                    fontsDir = candidate;
            }
        }
        if (fontsDir is null)
            return;
        foreach (var path in Directory.EnumerateFiles(fontsDir, "Sarabun-*.ttf"))
        {
            using var stream = File.OpenRead(path);
            QuestPDF.Drawing.FontManager.RegisterFont(stream);
        }
    }

    [Fact]
    public async Task PackClinical01_WritesPackageFile()
    {
        var templatesRoot = HprpTestAssets.TemplatesRoot();
        var packages = Path.GetFullPath(Path.Combine(templatesRoot, "..", "..", "packages"));
        Directory.CreateDirectory(packages);
        var options = Options.Create(new HprpTemplateOptions
        {
            RootPath = templatesRoot,
            PackagesRootPath = packages,
            PackagesWritePath = packages,
        });
        var store = new FileHprpTemplateStore(options);
        var pack = new HprpPackService(options, store);
        var packed = await pack.PackTemplateIdAsync(ClinicalReportCatalog.HctEpo);
        Assert.Single(packed);
        var output = packed[0].OutputPath;
        Assert.True(File.Exists(output));
        Assert.EndsWith("clinical-01-hct-epo.hprp", output, StringComparison.OrdinalIgnoreCase);
    }

    private static HprpPackage LoadClinical01Package(string templatesRoot)
    {
        var dir = Path.Combine(templatesRoot, "reports", ClinicalReportCatalog.HctEpo);
        return new HprpPackage
        {
            Manifest = JsonSerializer.Deserialize<HprpManifest>(
                File.ReadAllText(Path.Combine(dir, "manifest.json")),
                HprpJson.Options)!,
            Layout = JsonSerializer.Deserialize<HprpLayout>(
                File.ReadAllText(Path.Combine(dir, "layout.json")),
                HprpJson.Options)!,
            LabelsByLanguage = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["th"] = JsonSerializer.Deserialize<Dictionary<string, string>>(
                    File.ReadAllText(Path.Combine(dir, "labels.th.json")),
                    HprpJson.Options)!,
            },
        };
    }

    private static ClinicalDefaultReportRenderer CreateDesignerRenderer(
        FileHprpTemplateStore store,
        HprpTablePresetCatalog presets,
        HprpHeaderPresetCatalog headers)
    {
        var composer = new ClinicalDefaultComposer(
            new FixedSectionResolver<IReportHeaderSection>(new EmptyHeaderSection()),
            new FixedSectionResolver<IReportFooterSection>(new EmptyFooterSection()));

        return new ClinicalDefaultReportRenderer(
            new ClinicalDefaultDataProvider(store, new Clinical01HctEpoDataProvider(), presets, headers),
            composer,
            new QuestPdfRenderer());
    }

    private sealed class FixedSectionResolver<T>(T section) : ISectionResolver<T>
        where T : notnull
    {
        public T Resolve(PdfReportContext context) => section;
    }

    private sealed class EmptyHeaderSection : IReportHeaderSection
    {
        public void Compose(IContainer container, object data, PdfReportContext context) { }
    }

    private sealed class EmptyFooterSection : IReportFooterSection
    {
        public void Compose(IContainer container, object data, PdfReportContext context) { }
    }
}
