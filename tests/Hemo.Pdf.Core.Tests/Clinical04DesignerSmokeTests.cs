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
        Assert.Contains(
            package.Layout.Elements,
            e => string.Equals(e.Type, "group", StringComparison.OrdinalIgnoreCase)
                && e.Children is { Count: > 0 }
                && e.Children.Any(c =>
                    c.Segments?.Any(s =>
                        s.Bind != null
                        && s.Bind.Contains("$.dialysis.", StringComparison.Ordinal)) == true));
        Assert.Contains(
            package.Layout.Elements,
            e => string.Equals(e.Type, "group", StringComparison.OrdinalIgnoreCase)
                && string.Equals(e.Place, "beside", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            package.Layout.Elements,
            e => string.Equals(e.Type, "dense", StringComparison.OrdinalIgnoreCase));

        var groups = package.Layout.Elements
            .Where(e => string.Equals(e.Type, "group", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var dataGroups = groups
            .Where(e => string.Equals(e.Band, "content", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var signGroups = groups
            .Where(e => string.Equals(e.Band, "footer", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Equal(2, dataGroups.Count);
        Assert.Equal(2, signGroups.Count);
        Assert.All(dataGroups, g => Assert.DoesNotContain(
            g.Children!,
            c => (c.Id ?? "").Contains("sign", StringComparison.OrdinalIgnoreCase)
                || (c.Id ?? "").Contains("-sig", StringComparison.OrdinalIgnoreCase)));
        Assert.All(signGroups, g =>
        {
            Assert.True(g.Box.HMm >= 32f, g.Id + " needs sign space");
            Assert.Contains(
                g.Children!,
                c => c.Items?.Any(i => i.Bind != null
                    && i.Bind.Contains("doctorName", StringComparison.Ordinal)) == true);
        });
        foreach (var group in groups)
        {
            Assert.Equal(14f, group.Chrome?.SplitAtMm);
            Assert.NotNull(group.Children);
            foreach (var child in group.Children!)
            {
                Assert.True(string.IsNullOrEmpty(child.Chrome?.SegmentBorder), child.Id + " must not draw per-row ticks");
                if (string.Equals(child.Type, "field-row", StringComparison.OrdinalIgnoreCase))
                    Assert.True(child.Segments is { Count: >= 2 }, child.Id + " needs a date column spacer");
                if (string.Equals(child.Type, "box-text", StringComparison.OrdinalIgnoreCase))
                    Assert.True(child.Items is { Count: >= 2 }, child.Id + " needs a date column spacer");
            }
        }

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
            e => string.Equals(e.Band, "footer", StringComparison.OrdinalIgnoreCase)
                && string.Equals(e.Type, "group", StringComparison.OrdinalIgnoreCase));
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
