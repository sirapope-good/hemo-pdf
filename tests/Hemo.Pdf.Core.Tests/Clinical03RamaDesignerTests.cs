using System.IO.Compression;
using System.Text.Json;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Layouts.Hprp;
using Hemo.Pdf.Layouts.Template04_Hemosheet;
using Hemo.Pdf.Layouts.Template04_Hemosheet.Rama;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// HEM-1074 Rama variant: clinical-03 <c>rama-designer</c> — the Rama block-planner sections as
/// designer widgets. Render parity with the C# <c>rama</c> variant lives in the integration tests.
/// </summary>
[Collection(RepoPackagesCollection.Name)] // HEM-1074: touches repo packages/*.hprp
public class Clinical03RamaDesignerTests
{
    private const string TemplateId = "clinical-03-hemodialysis-record";
    private const string Variant = "rama-designer";

    public static TheoryData<string> Fixtures => new()
    {
        "rama", "hd-av", "hd-perm", "hdf-av", "empty-hd", "long", "no-ac",
    };

    [Fact]
    public void Variant_IsDesigner_ValidatesAndUsesRamaWidgets()
    {
        var package = LoadVariant();
        Assert.Equal(HprpManifestUi.RoleHemosheetDesignerVariant, package.Manifest.Ui?.Role);
        Assert.True(HprpLayoutModes.IsDesigner(package.Manifest));
        Assert.Equal(RamaHemosheetDesigner.LayoutKind, package.Manifest.LayoutKind);
        Assert.Equal("Rama", package.Manifest.LayoutProfile);
        Assert.Equal(Variant, package.Manifest.Variant);
        Assert.True(RamaHemosheetDesigner.IsRamaDesignerPackage(package));

        var validation = HprpValidator.Validate(package);
        Assert.True(validation.IsValid, string.Join("; ", validation.Errors));

        // Phase 2: rama-designer is 100% native designer elements (0 opaque dense sections).
        Assert.False(RamaHemosheetDesigner.HasDenseRamaWidgets(package));
        Assert.DoesNotContain(package.Layout.Elements, e => string.Equals(e.Type, HprpDesignerElementTypes.Dense, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("header", package.Layout.Elements[0].Band);
        Assert.Equal("footer", package.Layout.Elements[^1].Band);
        Assert.Empty(HprpLayoutRules.Check(package.Layout));
    }

    [Fact]
    public void RamaWidgets_HaveDesignerRecipes()
    {
        var recipes = HprpWidgetRecipes.Dense.Where(r => r.Id.StartsWith(HprpWidgetIds.HemosheetRamaPrefix)).ToList();
        Assert.Equal(HprpWidgetIds.HemosheetRamaFormWidgets.Count, recipes.Count);
        var dialysis = recipes.Single(r => r.Id == HprpWidgetIds.HemosheetRamaDialysis);
        Assert.Contains("columnHeaders", dialysis.InspectorFields);
    }

    [Fact]
    public void BaselineSections_MatchCSharpRamaVariant()
    {
        var rama = LoadVariant("rama");
        Assert.Equal(Describe(rama.Layout.Sections), Describe(RamaHemosheetDesigner.BaselineSections));
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void NativeRamaDesigner_MeasuresCleanly_AcrossAllFixtures(string fixture)
    {
        var package = LoadVariant();
        var vm = LoadFixture(fixture);
        var path = Path.Combine(RepoPath("assets"), "mock-data", $"template-04-hemosheet-{fixture}.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var sections = HemosheetDesignerMeasure.Measure(package, vm, doc.RootElement);
        Assert.NotNull(sections);
        Assert.NotEmpty(sections!);
        Assert.Equal("header", sections![0].Band);
        Assert.Equal("footer", sections[^1].Band);
    }

    [Fact]
    public void PlansFor_ConsentOnlyOnRamaProfile()
    {
        var consent = new HprpDesignerElement { Id = "c", Type = HprpDesignerElementTypes.Dense, Widget = HprpWidgetIds.HemosheetRamaConsent };
        var rama = LoadFixture("rama");
        Assert.Equal(HemosheetLayoutProfile.Rama, rama.LayoutContext.LayoutProfile);
        rama.LayoutContext.Features["showConsentBlock"] = true;
        Assert.Single(RamaHemosheetDesigner.PlansFor(consent, rama));

        var other = LoadFixture("hd-av");
        Assert.NotEqual(HemosheetLayoutProfile.Rama, other.LayoutContext.LayoutProfile);
        other.LayoutContext.Features["showConsentBlock"] = true;
        Assert.Empty(RamaHemosheetDesigner.PlansFor(consent, other));
    }

    [Fact]
    public void PageBands_PrintNoPlannerSection()
    {
        var vm = LoadFixture("rama");
        foreach (var e in LoadVariant().Layout.Elements.Where(e => e.Band is "header" or "footer"))
        {
            Assert.Empty(RamaHemosheetDesigner.NodesFor(e));
            Assert.Empty(RamaHemosheetDesigner.PlansFor(e, vm));
        }
    }

    [Fact]
    public void DialysisKeys_DropUnknownAndInsertSubstituteAfterVp()
    {
        var keys = RamaHemosheetDesigner.DialysisKeys(["เวลา", "bp", "VP", "TMP", "Bogus", "VP"])!.Value;
        Assert.Equal(["เวลา", "BP", "VP", "TMP"], keys.Hd);
        Assert.Equal(["เวลา", "BP", "VP", "Substitute total", "Substitute rate", "TMP"], keys.Hdf);

        var noVp = RamaHemosheetDesigner.DialysisKeys(["เวลา", "TMP"])!.Value;
        Assert.Equal(["เวลา", "Substitute total", "Substitute rate", "TMP"], noVp.Hdf);

        Assert.Null(RamaHemosheetDesigner.DialysisKeys(["Bogus", "Substitute total"]));
    }

    [Fact]
    public void DialysisElement_ColumnHeadersPickAndOrderColumns()
    {
        var element = new HprpDesignerElement
        {
            Id = "d",
            Type = HprpDesignerElementTypes.Dense,
            Widget = HprpWidgetIds.HemosheetRamaDialysis,
            ColumnHeaders = ["เวลา", "BP", "HR", "VP", "Total", "หมายเหตุ"],
        };
        var hd = RamaHemosheetDesigner.PlansFor(element, LoadFixture("hd-av")).Single();
        Assert.Equal(["เวลา", "BP", "HR", "VP", "Total", "หมายเหตุ"], hd.VisibleColumns);
        var hdf = RamaHemosheetDesigner.PlansFor(element, LoadFixture("hdf-av")).Single();
        Assert.Equal(["เวลา", "BP", "HR", "VP", "Substitute total", "Substitute rate", "Total", "หมายเหตุ"], hdf.VisibleColumns);
    }

    [Fact]
    public void Resolver_PicksRamaDesigner_ForRamaProfileOnly()
    {
        Assert.Equal(HemosheetLayoutProfile.Rama, HemosheetVariantResolver.ProfileOf(Variant));
        Assert.True(HemosheetVariantResolver.TryNormalize(" RAMA-Designer ", out var normalized));
        Assert.Equal(Variant, normalized);
    }

    [Fact]
    public void PackedVariant_MatchesTemplateFolder()
    {
        var file = Path.Combine(RepoPath("packages"), $"{TemplateId}.{Variant}.hprp");
        Assert.True(File.Exists(file), file);
        using var zip = ZipFile.OpenRead(file);
        var packedLayout = JsonSerializer.Deserialize<HprpLayout>(Read(zip, "layout.json"), HprpJson.Options)!;
        var packedManifest = JsonSerializer.Deserialize<HprpManifest>(Read(zip, "manifest.json"), HprpJson.Options)!;
        var folder = LoadVariant();
        Assert.Equal(folder.Manifest.LayoutMode, packedManifest.LayoutMode);
        Assert.Equal(folder.Manifest.Ui?.Role, packedManifest.Ui?.Role);
        Assert.Equal(
            folder.Layout.Elements.Select(e => (e.Id, e.Widget, e.Band, e.Box.HMm)),
            packedLayout.Elements.Select(e => (e.Id, e.Widget, e.Band, e.Box.HMm)));
    }

    private static List<string> Describe(IEnumerable<HprpSectionNode> nodes) =>
        nodes.Select(n => string.Join("|",
                n.Widget,
                n.Variant ?? "",
                n.When.ValueKind == JsonValueKind.Undefined ? "" : System.Text.RegularExpressions.Regex.Replace(n.When.GetRawText(), @"\s", ""),
                string.Join(",", n.Columns ?? []),
                n.ColumnsWhen is null ? "" : string.Join(";", n.ColumnsWhen.Select(kv => kv.Key + "=" + string.Join(",", kv.Value))),
                n.FixedLinesFrom ?? ""))
            .ToList();

    private static List<string> Describe(IEnumerable<HemosheetSectionPlan> plans) =>
        plans.Select(p => $"{p.SectionId}|{p.Variant}|{string.Join(",", p.VisibleColumns)}|{p.FixedLineCount}").ToList();

    private static HprpPackage LoadVariant(string variant = Variant)
    {
        var dir = Path.Combine(HprpTestAssets.TemplatesRoot(), "reports", TemplateId, "variants", variant);
        return new HprpPackage
        {
            Manifest = JsonSerializer.Deserialize<HprpManifest>(
                File.ReadAllText(Path.Combine(dir, HprpPackageReader.ManifestFileName)), HprpJson.Options)!,
            Layout = JsonSerializer.Deserialize<HprpLayout>(
                File.ReadAllText(Path.Combine(dir, HprpPackageReader.LayoutFileName)), HprpJson.Options)!,
        };
    }

    private static HemosheetReportViewModel LoadFixture(string name)
    {
        var path = Path.Combine(RepoPath(Path.Combine("assets", "mock-data")), $"template-04-hemosheet-{name}.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return HemosheetDataProvider.Map(doc.RootElement.Clone());
    }

    private static string Read(ZipArchive zip, string name)
    {
        using var r = new StreamReader(zip.GetEntry(name)!.Open());
        return r.ReadToEnd();
    }

    private static string RepoPath(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, relative);
            if (Directory.Exists(candidate)
                && !candidate.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(dir.FullName, "assets", "mock-data", "template-04-hemosheet-hd-av.json")))
                return candidate;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException(relative + " not found from " + AppContext.BaseDirectory);
    }
}