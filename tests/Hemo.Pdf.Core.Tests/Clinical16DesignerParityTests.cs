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
public class Clinical16DesignerParityTests
{
    static Clinical16DesignerParityTests()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    [Fact]
    public async Task Clinical16DesignerPackage_LandscapeKpisGridAndMultipage()
    {
        var templatesRoot = HprpTestAssets.TemplatesRoot();
        var package = LoadPackage(templatesRoot);

        var validation = HprpValidator.Validate(package);
        Assert.True(validation.IsValid, string.Join("; ", validation.Errors));
        Assert.Equal(HprpLayoutModes.Designer, package.Manifest.LayoutMode);
        Assert.Equal("unitMonth", package.Manifest.Ui?.EntryMode);
        Assert.Equal("landscape", package.Layout.Page?.Orientation?.ToLowerInvariant());
        Assert.Contains(
            package.Layout.Elements,
            e => string.Equals(e.Type, HprpDesignerElementTypes.Header, StringComparison.OrdinalIgnoreCase)
                && string.Equals(e.Preset, "clinical-header-adequacy", StringComparison.OrdinalIgnoreCase));
        var kpi = Assert.Single(
            package.Layout.Elements,
            e => e.Id == "kpi-subheader");
        Assert.Equal(HprpDesignerElementTypes.Group, kpi.Type, ignoreCase: true);
        var kpiBinds = (kpi.Children ?? [])
            .SelectMany(c => c.Items ?? [])
            .Select(i => i.Bind)
            .Where(b => !string.IsNullOrWhiteSpace(b))
            .ToList();
        Assert.Contains(kpiBinds, b => b!.Contains("twiceWeekly.count", StringComparison.Ordinal));
        Assert.Contains(kpiBinds, b => b!.Contains("threeTimesWeekly.count", StringComparison.Ordinal));
        Assert.Contains(kpiBinds, b => b!.Contains("totals.patientCount", StringComparison.Ordinal));
        Assert.Contains(kpiBinds, b => b!.Contains("totals.npcrBelow", StringComparison.Ordinal));
        Assert.Contains(kpiBinds, b => b!.Contains("totals.urrBelow", StringComparison.Ordinal));
        Assert.Contains(kpiBinds, b => b!.Contains("twiceWeekly.passPercent", StringComparison.Ordinal));
        Assert.Contains(
            package.Layout.Elements,
            e => string.Equals(e.Type, HprpDesignerElementTypes.DataGrid, StringComparison.OrdinalIgnoreCase));

        var sample = HprpStudioSamplePayloads.TryLoad(templatesRoot, ClinicalReportCatalog.AdequacySummary);
        Assert.NotNull(sample);
        Assert.True(sample.Value.TryGetProperty("kpis", out _));
        Assert.True(sample.Value.TryGetProperty("rows", out var rowsEl));
        Assert.True(rowsEl.GetArrayLength() >= 25);
        Assert.True(sample.Value.TryGetProperty("columnHeaders", out var headersEl));
        Assert.Equal(17, headersEl.GetArrayLength());
        Assert.True(sample.Value.TryGetProperty("title", out var titleEl));
        Assert.Contains('\n', titleEl.GetString() ?? "");

        var canvas = DesignerCanvasViewModel.FromPackage(package, sample);
        Assert.True(
            canvas.PageCount >= 2,
            $"Adequacy table must span at least 2 pages, got {canvas.PageCount} (flowH={canvas.ContentFlowHeightMm}mm).");

        var gridSlices = canvas.Pages
            .SelectMany(p => p.Elements)
            .Where(e => string.Equals(e.Type, HprpDesignerElementTypes.DataGrid, StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.True(gridSlices.Count >= 2, "data-grid should be sliced across pages.");
        Assert.Contains(gridSlices, e => (e.Chrome?.RowFrom ?? 0) == 0);
        Assert.Contains(gridSlices, e => (e.Chrome?.RowFrom ?? 0) > 0);

        var kpiOnLaterPages = canvas.Pages
            .Skip(1)
            .SelectMany(p => p.Elements)
            .Any(e => e.Id.StartsWith("kpi-", StringComparison.Ordinal));
        Assert.False(kpiOnLaterPages, "KPI blocks must not repeat on continuation pages.");
        Assert.Contains(
            canvas.Pages[0].Elements,
            e => e.Id == "kpi-row-titles");
        Assert.Contains(
            canvas.Pages[0].Elements,
            e => e.Id == "kpi-row-pass");

        foreach (var slice in gridSlices)
        {
            var bound = HprpBinder.BindDesignerDataGrid(slice, sample, new Dictionary<string, string>());
            Assert.NotNull(bound);
            Assert.Equal(17, bound!.Columns.Count);
            Assert.True(bound.Rows.Count > 0, "sliced data-grid must keep patient rows for PDF.");
            Assert.Contains(bound.Rows[0], cell => cell.Contains("ผู้ป่วย", StringComparison.Ordinal));
        }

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
            ReportTemplateId = ClinicalReportCatalog.AdequacySummary,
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
    public async Task PackClinical16_WritesPackageFile()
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
        var packed = await pack.PackTemplateIdAsync(ClinicalReportCatalog.AdequacySummary);
        Assert.Single(packed);
        Assert.True(File.Exists(packed[0].OutputPath));
        Assert.EndsWith("clinical-16-adequacy-summary.hprp", packed[0].OutputPath, StringComparison.OrdinalIgnoreCase);
    }

    private static HprpPackage LoadPackage(string templatesRoot)
    {
        var dir = Path.Combine(templatesRoot, "reports", ClinicalReportCatalog.AdequacySummary);
        return HprpPackageReader.ReadDirectory(dir);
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
