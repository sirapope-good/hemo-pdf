using System.Text.Json;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Core.Abstractions;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Context;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Core.Models;
using Hemo.Pdf.Layouts.Clinical;
using Hemo.Pdf.Layouts.Clinical.Clinical01_HctEpo;
using Hemo.Pdf.Rendering;
using Hemo.Pdf.Sections.Abstractions;
using Microsoft.Extensions.Options;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Hemo.Pdf.Core.Tests;

[Collection(RepoPackagesCollection.Name)] // HEM-1074: touches repo packages/*.hprp
public class Clinical10DesignerParityTests
{
    static Clinical10DesignerParityTests()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    [Fact]
    public async Task Clinical10DesignerPackage_ValidatesAndRendersPdf()
    {
        var templatesRoot = HprpTestAssets.TemplatesRoot();
        var package = LoadClinical10Package(templatesRoot);

        var validation = HprpValidator.Validate(package);
        Assert.True(validation.IsValid, string.Join("; ", validation.Errors));
        Assert.Equal(HprpLayoutModes.Designer, package.Manifest.LayoutMode);
        Assert.Contains(
            package.Layout.Elements,
            e => string.Equals(e.Type, HprpDesignerElementTypes.Group, StringComparison.OrdinalIgnoreCase)
                && string.Equals(e.Chrome?.Border, "thin", StringComparison.OrdinalIgnoreCase)
                && e.Children?.Any(c =>
                    string.Equals(c.Type, HprpDesignerElementTypes.FieldRow, StringComparison.OrdinalIgnoreCase)
                    && c.Segments?.Any(s =>
                        string.Equals(s.Kind, HprpFieldRowSegmentKinds.Options, StringComparison.OrdinalIgnoreCase)) == true) == true);
        Assert.Contains(
            package.Layout.Elements,
            e => string.Equals(e.Type, HprpDesignerElementTypes.Header, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            FlattenDesigner(package.Layout.Elements),
            e => string.Equals(e.Type, HprpDesignerElementTypes.DataGrid, StringComparison.OrdinalIgnoreCase));

        var sample = HprpStudioSamplePayloads.TryLoad(templatesRoot, ClinicalReportCatalog.PatientData);
        Assert.NotNull(sample);
        Assert.True(sample.Value.TryGetProperty("demographics", out _));
        Assert.True(sample.Value.TryGetProperty("dialysis", out _));
        Assert.True(sample.Value.TryGetProperty("header", out _));
        Assert.True(sample.Value.TryGetProperty("rows", out var rowsEl) && rowsEl.ValueKind == JsonValueKind.Array);
        Assert.True(rowsEl.GetArrayLength() >= 3);
        Assert.True(sample.Value.TryGetProperty("columnHeaders", out var headersEl));
        Assert.Equal(6, headersEl.GetArrayLength());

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
        var renderer = CreateDesignerRenderer(store, presets, headers);

        var context = new PdfReportContext
        {
            ReportTemplateId = ClinicalReportCatalog.PatientData,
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
    public async Task PackClinical10_WritesPackageFile()
    {
        var templatesRoot = HprpTestAssets.TemplatesRoot();
        var packages = FindRepoPackagesRoot(templatesRoot);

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
        var packed = await pack.PackTemplateIdAsync(ClinicalReportCatalog.PatientData);
        Assert.Single(packed);
        Assert.True(File.Exists(packed[0].OutputPath));
        Assert.EndsWith("clinical-10-patient-data.hprp", packed[0].OutputPath, StringComparison.OrdinalIgnoreCase);
    }

    private static string FindRepoPackagesRoot(string templatesRoot)
    {
        var dir = new DirectoryInfo(templatesRoot);
        DirectoryInfo? binFallback = null;
        while (dir is not null)
        {
            var packages = Path.Combine(dir.FullName, "packages");
            var hasClinical01 = File.Exists(Path.Combine(packages, "clinical-01-hct-epo.hprp"));
            var hasClinical07 = File.Exists(Path.Combine(packages, "clinical-07-lab.hprp"));
            if (hasClinical01 || hasClinical07)
            {
                var isUnderBin = packages.Contains(
                    $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
                    StringComparison.OrdinalIgnoreCase);
                if (!isUnderBin)
                    return packages;
                binFallback ??= new DirectoryInfo(packages);
            }

            dir = dir.Parent;
        }

        if (binFallback is not null)
            return binFallback.FullName;

        throw new DirectoryNotFoundException("repo packages/ folder not found from " + templatesRoot);
    }

    private static HprpPackage LoadClinical10Package(string templatesRoot)
    {
        var dir = Path.Combine(templatesRoot, "reports", ClinicalReportCatalog.PatientData);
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
                ["th"] = JsonSerializer.Deserialize<Dictionary<string, string>>(
                    File.ReadAllText(Path.Combine(dir, "labels.th.json")),
                    HprpJson.Options)!,
            },
        };
    }

    private static IEnumerable<HprpDesignerElement> FlattenDesigner(IEnumerable<HprpDesignerElement> elements)
    {
        foreach (var e in elements)
        {
            yield return e;
            if (e.Children is { Count: > 0 } kids)
            {
                foreach (var c in FlattenDesigner(kids))
                    yield return c;
            }
        }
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
