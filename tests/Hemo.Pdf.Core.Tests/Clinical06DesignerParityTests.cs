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
public class Clinical06DesignerParityTests
{
    static Clinical06DesignerParityTests()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    [Fact]
    public async Task Clinical06DesignerPackage_ValidatesAndRendersPdf()
    {
        var templatesRoot = HprpTestAssets.TemplatesRoot();
        var package = LoadClinical06Package(templatesRoot);

        var validation = HprpValidator.Validate(package);
        Assert.True(validation.IsValid, string.Join("; ", validation.Errors));
        Assert.Equal(HprpLayoutModes.Designer, package.Manifest.LayoutMode);
        Assert.Contains(
            package.Layout.Elements,
            e => string.Equals(e.Type, HprpDesignerElementTypes.DataGrid, StringComparison.OrdinalIgnoreCase)
                && e.Chrome?.RowHeightMm is > 0);

        var sample = HprpStudioSamplePayloads.TryLoad(templatesRoot, ClinicalReportCatalog.Medication);
        Assert.NotNull(sample);

        Assert.True(sample.Value.TryGetProperty("rows", out var rowsEl) && rowsEl.ValueKind == JsonValueKind.Array);
        Assert.True(rowsEl.GetArrayLength() >= 22 + 2, "sample should pad medication slots then Nurse/signer footer");
        var lastTwo = rowsEl.EnumerateArray().TakeLast(2).Select(r => r[0].GetString()).ToArray();
        Assert.Equal("Hemodialysis Nurse", lastTwo[0]);
        Assert.True(
            lastTwo[1] is "Nephrologist" or "Pharmacist",
            "second signer label should be Nephrologist or Pharmacist");
        Assert.True(sample.Value.TryGetProperty("reviewNote", out var reviewEl));
        Assert.StartsWith("**Review Med", reviewEl.GetString());
        Assert.Contains(
            package.Layout.Elements,
            e => string.Equals(e.Type, HprpDesignerElementTypes.BoxText, StringComparison.OrdinalIgnoreCase)
                && (e.Bind?.Contains("reviewNote", StringComparison.OrdinalIgnoreCase) == true
                    || (e.Text?.Contains("Review Med", StringComparison.OrdinalIgnoreCase) == true)));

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
            ReportTemplateId = ClinicalReportCatalog.Medication,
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
    public async Task PackClinical06_WritesPackageFile()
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
        var packed = await pack.PackTemplateIdAsync(ClinicalReportCatalog.Medication);
        Assert.Single(packed);
        Assert.True(File.Exists(packed[0].OutputPath));
        Assert.EndsWith("clinical-06-medication.hprp", packed[0].OutputPath, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- QE-12: data-grid keeps its authored box height and stretches rows (Studio parity) ----------

    [Theory]
    [InlineData(246f)]
    [InlineData(247f)] // saved DB revision clinical-06-medication/default/global#1
    public async Task Clinical06_GridKeepsSavedBoxHeight_AndStretchesRowsToFillIt(float gridHMm)
    {
        var templatesRoot = HprpTestAssets.TemplatesRoot();
        var package = LoadClinical06Package(templatesRoot);
        var layoutNode = System.Text.Json.Nodes.JsonNode.Parse(
            File.ReadAllText(Path.Combine(templatesRoot, "reports", ClinicalReportCatalog.Medication, "layout.json")))!.AsObject();
        var gridNode = layoutNode["elements"]!.AsArray().Select(n => n!.AsObject())
            .Single(n => n["type"]?.GetValue<string>() == "data-grid");
        gridNode["box"]!["hMm"] = gridHMm;
        package = new HprpPackage
        {
            Manifest = package.Manifest,
            Layout = JsonSerializer.Deserialize<HprpLayout>(layoutNode.ToJsonString(), HprpJson.Options)!,
            LabelsByLanguage = package.LabelsByLanguage,
        };

        var sample = HprpStudioSamplePayloads.TryLoad(templatesRoot, ClinicalReportCatalog.Medication);
        Assert.NotNull(sample);

        var canvas = Hemo.Pdf.Core.Models.DesignerCanvasViewModel.FromPackage(package, sample);
        Assert.Equal(1, canvas.PageCount);
        var page0 = canvas.Pages[0].Elements;
        var grid = page0.Single(e => string.Equals(e.Type, HprpDesignerElementTypes.DataGrid, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(24, grid.Chrome?.RowCount);
        Assert.Equal(gridHMm, grid.Box.HMm, 2);
        var note = page0.Single(e => e.Id == "review-note");
        Assert.True(note.Box.YMm >= grid.Box.YMm + gridHMm - 0.01f, "review note follows the full-height grid");
        Assert.True(note.Box.YMm + note.Box.HMm <= canvas.GuideTopMm + canvas.ContentFlowHeightMm + 60f, "review note stays on page 1");

        var bytes = await RenderClinical06Async(templatesRoot, package, sample.Value);
        var rules = HorizontalRules(bytes);
        // 1 header + 24 rows => 26 horizontal borders, evenly spaced over the box.
        var gridRules = rules.Where(y => y >= grid.Box.YMm - 0.6 && y <= grid.Box.YMm + gridHMm + 0.6).ToList();
        Assert.True(gridRules.Count >= 26, $"expected >= 26 grid rules, got {gridRules.Count}: {string.Join(",", gridRules)}");
        var top = gridRules.First();
        var bottom = gridRules.Last();
        Assert.InRange(bottom - top, gridHMm - 1.0, gridHMm + 1.0);
        var expectedStep = gridHMm / 25.0;
        for (var i = 1; i < gridRules.Count; i++)
            Assert.InRange(gridRules[i] - gridRules[i - 1], expectedStep - 0.6, expectedStep + 0.6);
    }

    [Fact]
    public void DataGridSplit_OverflowStillSlicesAndContinuationKeepsContentHeight()
    {
        var element = new HprpDesignerElement
        {
            Id = "grid",
            Type = HprpDesignerElementTypes.DataGrid,
            BindRows = "$.rows",
            Box = new HprpDesignerBox { WMm = 281, HMm = 200 },
            Chrome = new HprpChrome { RowHeightMm = 6.5f, HeaderHeightMm = 8f },
        };
        var rows = Enumerable.Range(0, 40).Select(i => new[] { i.ToString() }).ToArray();
        var data = JsonSerializer.SerializeToElement(new { rows });

        var (fitted, leftover) = HprpDesignerDataGridSplit.Fit(element, data, 8f + 6.5f * 10 + 0.2f);
        Assert.Equal(10, fitted.Chrome!.RowCount);
        Assert.Equal(8f + 65f, fitted.Box.HMm, 2);
        Assert.NotNull(leftover);
        Assert.Equal(10, leftover!.Chrome!.RowFrom);
        Assert.Equal(30, leftover.Chrome.RowCount);

        // Few rows, tall box: keep the box height, but never beyond the space left on the page.
        var few = JsonSerializer.SerializeToElement(new { rows = rows.Take(3).ToArray() });
        var (kept, none) = HprpDesignerDataGridSplit.Fit(element, few, 250f);
        Assert.Null(none);
        Assert.Equal(200f, kept.Box.HMm, 2);
        var (capped, _) = HprpDesignerDataGridSplit.Fit(element, few, 150f);
        Assert.Equal(150f, capped.Box.HMm, 2);
    }

    private async Task<byte[]> RenderClinical06Async(string templatesRoot, HprpPackage package, JsonElement sample)
    {
        var options = Options.Create(new HprpTemplateOptions
        {
            RootPath = templatesRoot,
            PackagesRootPath = Path.Combine(templatesRoot, "_no-packages"),
        });
        var store = new FileHprpTemplateStore(options);
        var presets = new HprpTablePresetCatalog(new HprpTablePresetStore(options));
        var headers = new HprpHeaderPresetCatalog(new HprpHeaderPresetStore(options));
        var renderer = CreateDesignerRenderer(store, presets, headers);
        var context = new PdfReportContext
        {
            ReportTemplateId = ClinicalReportCatalog.Medication,
            TenantCode = "local",
            Metadata = new ReportMetadata { Title = package.Manifest.DisplayName },
            Data = sample.Clone(),
            LayoutPackage = package,
        };
        return await renderer.RenderReportAsync(context, CancellationToken.None);
    }

    /// <summary>Distinct y positions (mm from top of page 1) of wide horizontal rules.</summary>
    private static List<double> HorizontalRules(byte[] pdf)
    {
        using var doc = UglyToad.PdfPig.PdfDocument.Open(pdf);
        var page = doc.GetPage(1);
        var ys = new List<double>();
        foreach (var path in page.Paths)
        {
            foreach (var sub in path)
            {
                var r = sub.GetBoundingRectangle();
                if (r is null)
                    continue;
                var rect = r.Value;
                if (rect.Height < 1.5 && rect.Width > 20)
                    ys.Add(Math.Round((page.Height - rect.Top) * 25.4 / 72.0, 1));
            }
        }

        return ys.Distinct().OrderBy(v => v).ToList();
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

    private static HprpPackage LoadClinical06Package(string templatesRoot)
    {
        var dir = Path.Combine(templatesRoot, "reports", ClinicalReportCatalog.Medication);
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
