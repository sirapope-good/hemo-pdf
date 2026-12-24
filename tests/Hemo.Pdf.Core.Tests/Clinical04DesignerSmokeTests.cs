using System.Linq;
using System.Text.Json;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Context;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Models;
using Hemo.Pdf.Layouts.Clinical.Clinical04_Prescription;
using Hemo.Pdf.Rendering;
using Microsoft.Extensions.Options;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Core.Tests;

[Collection(RepoPackagesCollection.Name)] // HEM-1074: touches repo packages/*.hprp
public class Clinical04DesignerSmokeTests
{
    static Clinical04DesignerSmokeTests()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    [Fact]
    public async Task DesignerPackage_ValidatesAndRendersPdf()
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
        var package = LoadPackage(templatesRoot);

        var validation = pack.Validate(package);
        Assert.True(validation.IsValid, string.Join("; ", validation.Errors));
        Assert.True(HprpLayoutModes.IsDesigner(package.Manifest));
        Assert.DoesNotContain(
            package.Layout.Elements,
            e => string.Equals(e.Type, "dense", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            package.Layout.Elements,
            e => string.Equals(e.Type, "field-row", StringComparison.OrdinalIgnoreCase));

        var tables = package.Layout.Elements
            .Where(e => string.Equals(e.Type, "config-table", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Equal(2, tables.Count);
        Assert.Contains(tables, t => t.PresetId == "prescription-review-v1");
        Assert.Contains(tables, t => t.PresetId == "physicians-order-v1");
        Assert.Contains(tables, t => string.Equals(t.Place, "beside", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            tables.SelectMany(t => t.Bindings),
            b => b.Path.Contains("dialysisFields[].label", StringComparison.Ordinal));
        Assert.Contains(
            tables.SelectMany(t => t.Bindings),
            b => b.Path.Contains("physicianOrderLines[].label", StringComparison.Ordinal));

        var signGroups = package.Layout.Elements
            .Where(e => string.Equals(e.Type, "group", StringComparison.OrdinalIgnoreCase)
                && string.Equals(e.Band, "footer", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Equal(2, signGroups.Count);
        Assert.All(signGroups, g =>
        {
            Assert.True(g.Box.HMm >= 32f, g.Id + " needs sign space");
            Assert.Contains(
                g.Children!,
                c => c.Items?.Any(i => i.Bind != null
                    && i.Bind.Contains("doctorName", StringComparison.Ordinal)) == true);
        });

        var sample = HprpStudioSamplePayloads.TryLoad(templatesRoot, ClinicalReportCatalog.Prescription);
        Assert.NotNull(sample);

        var renderer = new Clinical04PrescriptionReportRenderer(
            new Clinical04PrescriptionDataProvider(),
            new Clinical04PrescriptionComposer(store, presets, headers),
            new QuestPdfRenderer());

        var context = new PdfReportContext
        {
            ReportTemplateId = ClinicalReportCatalog.Prescription,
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
    public void Store_UsesUnpackedLayoutWithFooterSign()
    {
        var templatesRoot = HprpTestAssets.TemplatesRoot();
        var store = new FileHprpTemplateStore(Options.Create(new HprpTemplateOptions
        {
            RootPath = templatesRoot,
            PackagesRootPath = HprpTestAssets.RepoPackagesRoot(),
        }));
        var package = store.TryGetCached("local", ClinicalReportCatalog.Prescription);
        Assert.NotNull(package);
        Assert.Contains(
            package!.Layout.Elements,
            e => string.Equals(e.Type, "config-table", StringComparison.OrdinalIgnoreCase)
                && e.PresetId == "prescription-review-v1");
        Assert.Contains(
            package.Layout.Elements,
            e => string.Equals(e.Band, "footer", StringComparison.OrdinalIgnoreCase)
                && string.Equals(e.Type, "group", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PackClinical04_WritesPackageFile()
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
        var packed = await pack.PackTemplateIdAsync(ClinicalReportCatalog.Prescription);
        Assert.Single(packed);
        Assert.True(File.Exists(packed[0].OutputPath));
        Assert.Equal(
            Path.GetFullPath(Path.Combine(packages, "clinical-04-prescription.hprp")),
            Path.GetFullPath(packed[0].OutputPath),
            ignoreCase: true);
        Assert.True(new FileInfo(packed[0].OutputPath).Length > 1500);
    }

    private static HprpPackage LoadPackage(string templatesRoot)
    {
        var dir = Path.Combine(templatesRoot, "reports", ClinicalReportCatalog.Prescription);
        var labels = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var th = Path.Combine(dir, "labels.th.json");
        if (File.Exists(th))
        {
            labels["th"] = JsonSerializer.Deserialize<Dictionary<string, string>>(
                File.ReadAllText(th),
                HprpJson.Options)!;
        }

        return new HprpPackage
        {
            Manifest = JsonSerializer.Deserialize<HprpManifest>(
                File.ReadAllText(Path.Combine(dir, "manifest.json")),
                HprpJson.Options)!,
            Layout = JsonSerializer.Deserialize<HprpLayout>(
                File.ReadAllText(Path.Combine(dir, "layout.json")),
                HprpJson.Options)!,
            LabelsByLanguage = labels,
        };
    }
}
