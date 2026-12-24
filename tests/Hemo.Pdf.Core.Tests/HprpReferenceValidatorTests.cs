using System.Text.Json;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Library;

namespace Hemo.Pdf.Core.Tests;

/// <summary>Phase 4 reference validation: library presets, designer widgets, binds vs sample, old packs.</summary>
public class HprpReferenceValidatorTests
{
    private static readonly string Templates = HprpTestAssets.TemplatesRoot();

    public static IEnumerable<object[]> ReportFolders() =>
        Directory.EnumerateFiles(Path.Combine(Templates, "reports"), "manifest.json", SearchOption.AllDirectories)
            .Select(m => Path.GetRelativePath(Path.Combine(Templates, "reports"), Path.GetDirectoryName(m)!).Replace('\\', '/'))
            .OrderBy(x => x, StringComparer.Ordinal)
            .Select(x => new object[] { x });

    [Theory]
    [MemberData(nameof(ReportFolders))]
    public void RepoReports_HaveNoReferenceErrors(string folder)
    {
        var dir = Path.Combine(Templates, "reports", folder);
        var package = HprpPackageReader.ReadDirectory(dir);
        var reportDir = folder.Contains("/variants/") ? Path.Combine(Templates, "reports", folder.Split('/')[0]) : dir;
        var samplePath = Path.Combine(reportDir, "sample.json");
        JsonElement? sample = File.Exists(samplePath) ? JsonDocument.Parse(File.ReadAllText(samplePath)).RootElement.Clone() : null;

        var report = HprpReferenceValidator.Validate(package, new HprpReferenceContext
        {
            LibraryHas = FileLibraryHas,
            CanonicalHeaderId = HprpHeaderPresetStore.CanonicalId,
            Sample = sample,
        });
        Assert.True(report.IsValid, folder + ": " + string.Join(" | ", report.Errors));
    }

    /// <summary>
    /// A pre-Phase-4 .hprp (manifest/layout/labels at the zip root, no library/ folder, engine 1) still reads and
    /// validates. The zips are built in memory from the report folders — the same files PackAll writes to packages/ —
    /// so this test never opens packages/*.hprp while other tests re-pack them.
    /// </summary>
    [Theory]
    [MemberData(nameof(ReportFolders))]
    public void OldFormatPackages_AreBackwardCompatible(string folder)
    {
        var dir = Path.Combine(Templates, "reports", folder);
        using var buffer = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
            {
                var entry = zip.CreateEntry(Path.GetFileName(file));
                using var target = entry.Open();
                using var source = File.OpenRead(file);
                source.CopyTo(target);
            }
        }
        buffer.Position = 0;
        var package = HprpPackageReader.ReadZip(buffer, folder + ".hprp");
        Assert.Empty(package.EmbeddedLibrary);
        Assert.True(package.Manifest.EngineVersion <= HprpEngine.CurrentVersion);
        Assert.True(HprpValidator.Validate(package).IsValid, folder);
    }

    [Fact]
    public void Designer_UnsupportedDenseWidget_IsAnError_SupportedIsNot()
    {
        var bad = Designer("""{"id":"w","type":"dense","widget":"hemosheet.labs","x":0,"y":0,"w":10,"h":10}""");
        var report = HprpReferenceValidator.Validate(bad);
        Assert.Contains(report.Errors, e => e.Contains("hemosheet.labs") && e.Contains("not supported in designer"));

        var good = Designer($$"""{"id":"w","type":"dense","widget":"{{HprpWidgetIds.ClinicalSoapTable}}","x":0,"y":0,"w":10,"h":10}""");
        Assert.True(HprpReferenceValidator.Validate(good).IsValid);
    }

    [Fact]
    public void MissingPreset_IsAnError_UnlessEmbeddedOrInLibrary()
    {
        var package = Designer("""{"id":"t","type":"config-table","presetId":"ghost-table","x":0,"y":0,"w":10,"h":10}""");
        var none = HprpReferenceValidator.Validate(package, new HprpReferenceContext { LibraryHas = (_, _) => false });
        Assert.Contains(("tables", "ghost-table"), none.MissingLibraryItems);
        Assert.False(none.IsValid);

        var inLibrary = HprpReferenceValidator.Validate(package, new HprpReferenceContext { LibraryHas = (k, id) => k == "tables" && id == "ghost-table" });
        Assert.True(inLibrary.IsValid);

        var embedded = new HprpPackage
        {
            Manifest = package.Manifest,
            Layout = package.Layout,
            LabelsByLanguage = package.LabelsByLanguage,
            EmbeddedLibrary =
            [
                new HprpEmbeddedLibraryItem
                {
                    Kind = "tables",
                    Id = "ghost-table",
                    Content = JsonDocument.Parse("""{"id":"ghost-table","columns":[{"id":"a"}]}""").RootElement.Clone(),
                },
            ],
        };
        Assert.True(HprpReferenceValidator.Validate(embedded, new HprpReferenceContext { LibraryHas = (_, _) => false }).IsValid);

        // No library context (offline validation): references cannot be checked, so nothing is reported.
        Assert.True(HprpReferenceValidator.Validate(package).IsValid);
    }

    [Fact]
    public void Binds_NotInSample_AreWarnings_AndLayoutModeMismatchWarns()
    {
        var package = Designer("""
            {"id":"a","type":"box-text","bind":"$.patient.name","x":0,"y":0,"w":10,"h":5},
            {"id":"b","type":"box-text","bind":"$.patient.nickname","x":0,"y":5,"w":10,"h":5},
            {"id":"c","type":"data-grid","bindRows":"$.rows","x":0,"y":10,"w":10,"h":5}
            """, extraLayout: "\"sections\":[{\"id\":\"s\",\"type\":\"spacer\"}],");
        var sample = JsonDocument.Parse("""{"patient":{"name":"x"},"rows":[{"a":1}]}""").RootElement;
        var report = HprpReferenceValidator.Validate(package, new HprpReferenceContext { Sample = sample });
        Assert.True(report.IsValid);
        Assert.Contains(report.Warnings, w => w.Contains("$.patient.nickname"));
        Assert.DoesNotContain(report.Warnings, w => w.Contains("$.patient.name'"));
        Assert.Contains(report.Warnings, w => w.Contains("layout.sections is ignored"));
        Assert.True(report.CheckedBinds >= 3);
    }

    [Fact]
    public void Binds_WithoutDollarPrefix_AreChecked_LikeTheRendererReadsThem()
    {
        // Review fix 1: field-row / box-text / header render "demographics.gender" as "$.demographics.gender",
        // so the validator must check them too (it used to skip them and report nothing).
        var package = Designer("""
            {"id":"a","type":"box-text","bind":"patient.name","x":0,"y":0,"w":10,"h":5},
            {"id":"b","type":"box-text","bind":"patient.nickname","x":0,"y":5,"w":10,"h":5}
            """);
        var sample = JsonDocument.Parse("""{"patient":{"name":"x"}}""").RootElement;
        var report = HprpReferenceValidator.Validate(package, new HprpReferenceContext { Sample = sample });
        Assert.True(report.IsValid);
        Assert.Equal(2, report.CheckedBinds);
        Assert.Contains(report.Warnings, w => w.Contains("'patient.nickname' is not in the sample data"));
        Assert.DoesNotContain(report.Warnings, w => w.Contains("'patient.name'"));
    }

    [Theory]
    [InlineData("$.a.b", true)]
    [InlineData("$.A.B", true)]
    [InlineData("$.a.c", false)]
    [InlineData("$.list[0].x", true)]
    [InlineData("$.list[].x", true)]
    [InlineData("$.list[5].x", null)]
    [InlineData("$.list.length", true)]
    [InlineData("$.empty[].x", null)]
    [InlineData("$.nil.x", null)]
    [InlineData("labels.title", false)]
    [InlineData("a.b", true)]
    [InlineData(".a.b", true)]
    [InlineData("a.typo", false)]
    [InlineData("$branding.sectionHeaderBackground", null)]
    public void Resolves_Paths(string bind, bool? expected)
    {
        var root = JsonDocument.Parse("""{"a":{"b":1},"list":[{"x":1}],"empty":[],"nil":null}""").RootElement;
        Assert.Equal(expected, HprpReferenceValidator.Resolves(root, bind));
    }

    private static bool FileLibraryHas(string kind, string id)
    {
        var canonical = kind == HprpLibraryKinds.Headers ? HprpHeaderPresetStore.CanonicalId(id) : id;
        return File.Exists(Path.Combine(Templates, "presets", kind, canonical + ".json"));
    }

    private static HprpPackage Designer(string elements, string extraLayout = "")
    {
        var manifest = """{"id":"t-validate","displayName":"t","layoutMode":"designer","defaultLanguage":"th"}""";
        var layout = "{" + extraLayout + "\"page\":{\"size\":\"A4\"},\"elements\":[" + elements + "]}";
        var dir = Path.Combine(Path.GetTempPath(), "hprp-val-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "manifest.json"), manifest);
            File.WriteAllText(Path.Combine(dir, "layout.json"), layout);
            File.WriteAllText(Path.Combine(dir, "labels.th.json"), "{}");
            return HprpPackageReader.ReadDirectory(dir);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
