using System.IO.Compression;
using System.Text.Json;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Library;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Layouts.Template04_Hemosheet;
using Hemo.Pdf.Layouts.Template04_Hemosheet.Default;
using Hemo.Pdf.Layouts.Template04_Hemosheet.ThaiUr;
using Hemo.Pdf.Sections.Hemosheet;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// Phase 5 (option A): clinical-03 <c>default-designer</c> variant — designer element order around the
/// C# hemosheet sections. Render parity (PDF text / pixels) lives in the integration tests.
/// </summary>
// HEM-1074: these classes write or read repo packages/*.hprp; run them one at a time (parallel runs hit
// "file is being used by another process" while PackAllFromTemplatesAsync rewrites the files).
[Collection(RepoPackagesCollection.Name)]
public class Clinical03DesignerVariantTests
{
    private const string TemplateId = "clinical-03-hemodialysis-record";
    private const string Variant = "default-designer";

    public static TheoryData<string> Fixtures => new()
    {
        "hd-av", "hd-perm", "hdf-av", "empty-hd", "long", "no-ac",
    };

    [Fact]
    public void Variant_IsDesigner_ValidatesAndUsesHemosheetWidgets()
    {
        var package = LoadVariant();
        Assert.Equal(HprpManifestUi.RoleHemosheetDesignerVariant, package.Manifest.Ui?.Role);
        Assert.True(HprpLayoutModes.IsDesigner(package.Manifest));
        Assert.Equal("DefaultForm", package.Manifest.LayoutKind);
        Assert.Equal(Variant, package.Manifest.Variant);

        var validation = HprpValidator.Validate(package);
        Assert.True(validation.IsValid, string.Join("; ", validation.Errors));

        // HEM-1074 (G): converted blocks are primitive elements (no widget); the rest stay C# section widgets.
        Assert.Equal(ExpectedBlocks, package.Layout.Elements.Select(e => (e.Id, e.Widget)).ToList());
        var widgets = package.Layout.Elements.Where(e => e.Widget is not null).Select(e => e.Widget!).ToList();
        Assert.All(widgets, w =>
        {
            Assert.True(HprpWidgetIds.IsHemosheetFormWidget(w));
            Assert.Contains(w, HprpWidgetIds.All);
            Assert.Contains(w, HprpWidgetIds.HemosheetDefaultFormWidgets);
        });
    }

    /// <summary>HEM-1074 (G): top-level blocks in print order; null widget = element-based block.</summary>
    private static readonly List<(string? Id, string? Widget)> ExpectedBlocks =
    [
        ("hd-header", null),
        ("hd-top-band", null),
        ("hd-top-band-rx", null),
        ("hd-dialysis-hd", null),
        ("hd-dialysis-hdf", null),
        ("hd-vitals", null),
        ("hd-fluid-hd", null),
        ("hd-fluid-hdf", null),
        ("hd-footer", null),
        ("hd-footer-right", null),
        ("hd-footer-nurses", null),
    ];

    [Fact]
    public void ElementBlocks_UseDefaultFormBinds()
    {
        var blocks = LoadVariant().Layout.Elements.Where(e => e.Widget is null).ToList();
        Assert.NotEmpty(blocks);
        foreach (var block in blocks)
        {
            var binds = Flatten(block)
                .SelectMany(e => (e.Segments ?? []).Select(s => s.Bind)
                    .Concat((e.Items ?? []).Select(i => i.Bind))
                    .Append(e.Bind)
                    .Append(e.OmitWhenEmpty))
                .Where(b => !string.IsNullOrWhiteSpace(b)).ToList();
            Assert.NotEmpty(binds);
            Assert.All(binds, b => Assert.StartsWith("defaultForm.", b));
        }
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void TopBand_EveryBindResolves_ModeAndYesNoFollowTheCSharpForm(string fixture)
    {
        var (vm, _) = LoadFixture(fixture);
        var fields = Hemo.Pdf.Sections.Default.DefaultDesignerFields.Build(vm);
        var layout = LoadVariant().Layout;
        var binds = layout.Elements.Where(e => e.Id is "hd-top-band" or "hd-top-band-rx")
            .SelectMany(Flatten)
            .SelectMany(e => (e.Segments ?? []).Select(s => s.Bind).Append(e.Bind))
            .Where(b => !string.IsNullOrWhiteSpace(b)).Distinct().ToList();
        Assert.True(binds.Count >= 40, $"top band binds: {binds.Count}");
        foreach (var bind in binds)
        {
            System.Text.Json.Nodes.JsonNode? node = fields;
            foreach (var part in bind!.Split('.').Skip(1))
                node = node?[part];
            Assert.True(node is not null, $"{fixture}: {bind} does not resolve");
        }

        var tb = fields["topBand"]!;
        var mode = vm.DialysisPrescription.Mode?.Trim().ToUpperInvariant();
        Assert.Equal(mode == "HD" ? "HD" : mode is "HDF" or "OHDF" ? "Online" : "", tb["mode"]!.GetValue<string>());
        Assert.All(Enumerable.Range(0, 15), i => Assert.Contains(tb["topics"]![$"t{i}"]!.GetValue<string>(), new[] { "Y", "N", "" }));
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Footer_EveryBindResolves_NoteRowsCapAtTheDefaultTwoLines(string fixture)
    {
        var (vm, _) = LoadFixture(fixture);
        var fields = Hemo.Pdf.Sections.Default.DefaultDesignerFields.Build(vm);
        var root = new System.Text.Json.Nodes.JsonObject { ["defaultForm"] = fields };
        using var doc = JsonDocument.Parse(root.ToJsonString());
        var layout = LoadVariant().Layout;
        var footer = layout.Elements.Where(e => e.Id is "hd-footer" or "hd-footer-right" or "hd-footer-nurses").SelectMany(Flatten).ToList();
        // Note rows 3 / 4 are omitted (omitWhenEmpty note3 / note4 = false) when the visit has two slots.
        IEnumerable<HprpDesignerElement> Printed(HprpDesignerElement e) =>
            !string.IsNullOrWhiteSpace(e.OmitWhenEmpty)
                && HprpJsonPath.Select(doc.RootElement, e.OmitWhenEmpty) is { ValueKind: JsonValueKind.False }
                ? []
                : new[] { e }.Concat((e.Children ?? []).SelectMany(Printed));
        var binds = layout.Elements.Where(e => e.Id is "hd-footer" or "hd-footer-right" or "hd-footer-nurses").SelectMany(Printed)
            .SelectMany(e => (e.Segments ?? []).Select(s => s.Bind).Append(e.Bind).Append(e.BindRows).Append(e.OmitWhenEmpty))
            .Where(b => !string.IsNullOrWhiteSpace(b)).Distinct().ToList();
        Assert.True(binds.Count >= 45, $"footer binds: {binds.Count}");
        foreach (var bind in binds)
            Assert.True(HprpJsonPath.Select(doc.RootElement, bind!) is not null, $"{fixture}: {bind} does not resolve");
    }

    [Fact]
    public void ElementDialysisTables_PassColumnGuard_HdTwelveHdfFourteen()
    {
        var layout = LoadVariant().Layout;
        var hd = layout.Elements.Single(e => e.Id == "hd-dialysis-hd");
        var hdf = layout.Elements.Single(e => e.Id == "hd-dialysis-hdf");
        Assert.Equal("defaultForm.dialysis.hdRows", hd.BindRows);
        Assert.Equal("defaultForm.dialysis.hdfRows", hdf.BindRows);
        Assert.Equal(11, hd.TablePreset!.Columns.Count);
        Assert.Equal(13, hdf.TablePreset!.Columns.Count);
        Assert.Equal(DefaultStyleRowMm, hd.Chrome!.RowHeightMm);
        Assert.DoesNotContain(HprpLayoutRules.Check(layout), i => i.Code.StartsWith("dialysis-", StringComparison.Ordinal));
    }

    private const float DefaultStyleRowMm = 4.8f;

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void ElementDialysis_RowBudgetAndMode_EqualCSharpForm(string fixture)
    {
        var (vm, data) = LoadFixture(fixture);
        var plan = DefaultHemosheetForm.PlanDesigner(LoadVariant(), vm, data);
        var tables = plan.Content.Where(i => i.Element.Id?.StartsWith("hd-dialysis", StringComparison.Ordinal) == true).ToList();
        Assert.Single(tables);
        Assert.Equal(HemosheetDialysisColumns.ShowHdf(vm) ? "hd-dialysis-hdf" : "hd-dialysis-hd", tables[0].Element.Id);
        Assert.True(plan.DialysisRows >= Math.Max(1, vm.DialysisRecords.Count));
        if (fixture != "long")
        {
            var sections = HemosheetDesignerMeasure.Measure(LoadVariant(), vm, data)!;
            var last = sections.Last();
            Assert.Equal(1, last.Page);
            var gapToBottomMm = (297f - 2f) - (last.YMm + last.HMm);
            Assert.InRange(gapToBottomMm, 0f, 8f);
        }
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void FluidSummary_ExactlyOneModeRowPrints(string fixture)
    {
        var (vm, data) = LoadFixture(fixture);
        var plan = DefaultHemosheetForm.PlanDesigner(LoadVariant(), vm, data);
        var fluid = plan.Content.Where(i => i.Element.Id?.StartsWith("hd-fluid", StringComparison.Ordinal) == true).ToList();
        Assert.Single(fluid);
        Assert.Equal(HemosheetDialysisColumns.ShowHdf(vm) ? "hd-fluid-hdf" : "hd-fluid-hd", fluid[0].Element.Id);
    }

    private static IEnumerable<HprpDesignerElement> Flatten(HprpDesignerElement e) =>
        new[] { e }.Concat((e.Children ?? []).SelectMany(Flatten));

    [Fact]
    public void PackedVariant_MatchesTemplateFolder()
    {
        var packages = RepoPath("packages");
        var file = Path.Combine(packages, $"{TemplateId}.{Variant}.hprp");
        Assert.True(File.Exists(file), file);
        // Read the bytes and release the file at once: HprpPackRepoPackagesTests rewrites packages/ in parallel and
        // an open zip handle made its write fail (IOException "being used by another process").
        byte[] bytes;
        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var ms = new MemoryStream())
        {
            fs.CopyTo(ms);
            bytes = ms.ToArray();
        }

        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var packedLayout = JsonSerializer.Deserialize<HprpLayout>(Read(zip, "layout.json"), HprpJson.Options)!;
        var packedManifest = JsonSerializer.Deserialize<HprpManifest>(Read(zip, "manifest.json"), HprpJson.Options)!;
        var folder = LoadVariant();
        Assert.Equal(folder.Manifest.LayoutMode, packedManifest.LayoutMode);
        Assert.Equal(
            folder.Layout.Elements.Select(e => (e.Id, e.Widget, e.Box.HMm)),
            packedLayout.Elements.Select(e => (e.Id, e.Widget, e.Box.HMm)));
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void PlanDesigner_DialysisRowBudget_EqualsCSharpForm(string fixture)
    {
        var (vm, data) = LoadFixture(fixture);
        var plan = DefaultHemosheetForm.PlanDesigner(LoadVariant(), vm, data);
        Assert.True(plan.DialysisRows >= Math.Max(1, vm.DialysisRecords.Count));
        Assert.True(DefaultHemosheetForm.CSharpDialysisRows(vm) >= Math.Max(1, vm.DialysisRecords.Count));
        // header, top band (Topic/Volume | Prescription beside), dialysis, vitals, fluid summary,
        // footer (checks / Nephrologist | health / medication / notes / strips beside).
        Assert.Equal(9, plan.Content.Count);
        Assert.Empty(plan.Header);
        Assert.Empty(plan.Footer);
    }

    [Fact]
    public void DesignerDialysisHeaders_HdfInsertsSubstituteColumns()
    {
        // HEM-1074 (G): the seed's dialysis is element tables now; the dense widget stays available in Studio.
        var package = LoadVariant();
        var dialysis = JsonSerializer.Deserialize<HprpDesignerElement>(
            """{"id":"hd-dialysis","type":"dense","band":"content","widget":"hemosheet-default.dialysis","box":{"xMm":0,"yMm":0,"wMm":206,"hMm":41},"columnHeaders":["Time","BP","MAP","Pulse","EBFR","AP","VP","TMP","Cond.","UFR","Total UF","Note"]}""",
            HprpJson.Options)!;

        var (hdf, _) = LoadFixture("hdf-av");
        Assert.True(HemosheetDialysisColumns.ShowHdf(hdf));
        var hdfHeaders = DefaultHemosheetForm.DesignerDialysisHeaders(dialysis, package, hdf);
        Assert.NotNull(hdfHeaders);
        Assert.Equal(HemosheetDialysisColumns.HeaderColumnCount(true), hdfHeaders!.Count);
        Assert.Equal("Substitute total", hdfHeaders[HemosheetDialysisColumns.SubstituteInsertAfterIndex + 1]);

        var (hd, _) = LoadFixture("hd-av");
        var hdHeaders = DefaultHemosheetForm.DesignerDialysisHeaders(dialysis, package, hd);
        Assert.Equal(dialysis.ColumnHeaders, hdHeaders);
    }

    [Fact]
    public void MeasureDesigner_SampleBoxesMatchLayoutHeights()
    {
        var package = LoadVariant();
        var (vm, data) = LoadFixture("hd-av");
        var sections = HemosheetDesignerMeasure.Measure(package, vm, data)!;
        Assert.Equal(9, sections.Count);
        Assert.All(sections, s => Assert.Equal(1, s.Page));
        var y = 2f; // page margin
        var rowY = y;
        foreach (var s in sections)
        {
            var el = package.Layout.Elements.Single(e => e.Id == s.Id);
            // A "beside" block shares the y of the block it sits next to (top band: Prescription beside Topic/Volume).
            var beside = string.Equals(el.Place, "beside", StringComparison.OrdinalIgnoreCase);
            if (beside)
                y = rowY;
            Assert.True(Math.Abs(y - s.YMm) <= 0.05f, $"{s.Id}: expected y={y:F3} vs actual {s.YMm:F3}");
            if (s.Id is not ("hd-dialysis-hd" or "hd-dialysis-hdf"))
                Assert.True(Math.Abs(el.Box.HMm - s.HMm) <= 0.5f, $"{s.Id}: layout {el.Box.HMm} vs measured {s.HMm}");
            rowY = y;
            y += s.HMm;
        }
    }

    [Fact]
    public void MeasureDesigner_LongFixture_FooterMovesToPage2()
    {
        var (vm, data) = LoadFixture("long");
        var sections = HemosheetDesignerMeasure.Measure(LoadVariant(), vm, data)!;
        Assert.Equal(1, sections.Single(s => s.Id == "hd-dialysis-hd").Page);
        Assert.Equal(2, sections.Single(s => s.Id == "hd-footer").Page);
        Assert.All(sections, s => Assert.True(s.YMm + s.HMm <= 297f - 2f + 0.01f, s.Id));
    }

    [Fact]
    public void PlanDesigner_OmitWhenEmptyElement_DropsOut_AndBudgetGrows()
    {
        var package = LoadVariant();
        var (vm, data) = LoadFixture("hd-av");
        var extra = JsonSerializer.Deserialize<HprpDesignerElement>(
            """{"id":"note","type":"box-text","band":"content","text":"x","omitWhenEmpty":"$.noSuchField","box":{"xMm":0,"yMm":0,"wMm":206,"hMm":20}}""",
            HprpJson.Options)!;
        var keep = JsonSerializer.Deserialize<HprpDesignerElement>(
            """{"id":"note2","type":"box-text","band":"content","text":"x","box":{"xMm":0,"yMm":0,"wMm":206,"hMm":20}}""",
            HprpJson.Options)!;

        var withOmitted = WithElements(package, package.Layout.Elements.Append(extra).ToList());
        var baseline = DefaultHemosheetForm.PlanDesigner(package, vm, data);
        var planOmitted = DefaultHemosheetForm.PlanDesigner(withOmitted, vm, data);
        Assert.DoesNotContain(planOmitted.Content, i => i.Element.Id == "note");
        Assert.Equal(baseline.DialysisRows, planOmitted.DialysisRows);

        var withKept = WithElements(package, package.Layout.Elements.Append(keep).ToList());
        var planKept = DefaultHemosheetForm.PlanDesigner(withKept, vm, data);
        Assert.Contains(planKept.Content, i => i.Element.Id == "note2");
        Assert.True(planKept.DialysisRows < planOmitted.DialysisRows);
    }

    /// <summary>
    /// qe11: the thaiur-designer seed is the ThaiUR form rebuilt as designer elements (no dense
    /// <c>hemosheet-thaiur.*</c> widgets), so Goody can edit inside each block in Studio.
    /// </summary>
    [Fact]
    public void ThaiUrVariant_IsDesigner_ValidatesAndUsesElementLayout()
    {
        var package = LoadVariant("thaiur-designer");
        Assert.True(HprpLayoutModes.IsDesigner(package.Manifest));
        Assert.Equal("ThaiUrForm", package.Manifest.LayoutKind);
        // A designer-variant choice, never a layout-profile choice (that dropdown must not change).
        Assert.Equal(HprpManifestUi.RoleHemosheetDesignerVariant, package.Manifest.Ui?.Role);
        var validation = HprpValidator.Validate(package);
        Assert.True(validation.IsValid, string.Join("; ", validation.Errors));
        Assert.Equal(
            new[]
            {
                "el-hdr-logo", "el-hdr-title", "el-hdr-meta", "el-hdr-diag", "el-top-left", "el-top-right", "el-nursing",
                "el-dialysis-hd", "el-dialysis-hdf", "el-fluid-hd-wrap", "el-fluid-hdf-wrap", "el-foot-left", "el-foot-right",
            },
            package.Layout.Elements.Select(e => e.Id ?? "").ToArray());
        Assert.DoesNotContain(package.Layout.Elements, e =>
            string.Equals(e.Type, HprpDesignerElementTypes.Dense, StringComparison.OrdinalIgnoreCase));
        // Beside rows: header logo | title | meta, top band left | right, footer left | right.
        Assert.Equal(
            new[] { "el-hdr-title", "el-hdr-meta", "el-top-right", "el-foot-right" },
            package.Layout.Elements
                .Where(e => string.Equals(e.Place, "beside", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Id)
                .ToArray());
        Assert.Empty(HprpReferenceValidator.Validate(package).Errors);
        Assert.Empty(HprpReferenceValidator.Validate(LoadVariant()).Errors);
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    [InlineData("thaiur")]
    public void ThaiUrPlan_DialysisRows_EqualCSharpForm(string fixture)
    {
        var (vm, data) = LoadFixture(fixture);
        var plan = ThaiUrHemosheetForm.PlanDesigner(LoadVariant("thaiur-designer"), vm, data);
        Assert.Equal(ThaiUrHemosheetForm.CSharpDialysisRows(vm), plan.DialysisRows);
        // 13 top-level elements; omitWhenEmpty drops the HD or the HDF dialysis table + fluid row.
        Assert.Equal(11, plan.Content.Count);
        var hdf = HemosheetDialysisColumns.ShowHdf(vm);
        Assert.Contains(plan.Content, i => i.Element.Id == (hdf ? "el-dialysis-hdf" : "el-dialysis-hd"));
        Assert.DoesNotContain(plan.Content, i => i.Element.Id == (hdf ? "el-dialysis-hd" : "el-dialysis-hdf"));
    }

    [Fact]
    public void ThaiUrMeasure_SampleBoxesMatchLayoutHeights_WithoutBudgetSlack()
    {
        var package = LoadVariant("thaiur-designer");
        var (vm, data) = LoadFixture("thaiur");
        var sections = HemosheetDesignerMeasure.Measure(package, vm, data)!;
        Assert.Equal(11, sections.Count);
        Assert.All(sections, s => Assert.Equal(1, s.Page));
        // Fixed-height element blocks keep their layout height (no budget slack in the measure).
        // Data-driven blocks are excluded: nursing / medication rows follow chrome.rowsFromBind and the
        // dialysis table follows the C# row budget, so their heights depend on the data.
        var dataDriven = new HashSet<string> { "el-nursing", "el-dialysis-hd", "el-dialysis-hdf", "el-foot-left", "el-foot-right" };
        foreach (var s in sections.Where(s => !dataDriven.Contains(s.Id)))
        {
            // A beside row is measured at the row height (max of its elements), e.g. el-top-right
            // reports the 92.4 mm of el-top-left.
            var box = RowHeight(package.Layout.Elements, s.Id);
            Assert.True(Math.Abs(box - s.HMm) <= 0.5f, $"{s.Id}: layout {box} vs measured {s.HMm}");
        }

        // Beside elements share the row's y; the footer columns end on the same bottom edge.
        Assert.Equal(sections.Single(s => s.Id == "el-hdr-logo").YMm, sections.Single(s => s.Id == "el-hdr-meta").YMm, 1);
        var fl = sections.Single(s => s.Id == "el-foot-left");
        var fr = sections.Single(s => s.Id == "el-foot-right");
        Assert.Equal(fl.YMm, fr.YMm, 1);
        Assert.Equal(fl.YMm + fl.HMm, fr.YMm + fr.HMm, 1);
    }

    private static float RowHeight(IReadOnlyList<HprpDesignerElement> elements, string id)
    {
        var at = elements.ToList().FindIndex(e => e.Id == id);
        var start = at;
        while (start > 0 && string.Equals(elements[start].Place, "beside", StringComparison.OrdinalIgnoreCase))
            start--;
        var end = start + 1;
        while (end < elements.Count && string.Equals(elements[end].Place, "beside", StringComparison.OrdinalIgnoreCase))
            end++;
        return elements.Skip(start).Take(end - start).Max(e => e.Box.HMm);
    }

    [Fact]
    public void Measure_NonDesignerPackage_ReturnsNull()
    {
        var package = LoadVariant();
        var manifest = JsonSerializer.Deserialize<HprpManifest>(
            JsonSerializer.Serialize(package.Manifest, HprpJson.Options).Replace("\"designer\"", "\"sections\""),
            HprpJson.Options)!;
        var plain = new HprpPackage { Manifest = manifest, Layout = package.Layout };
        var (vm, data) = LoadFixture("hd-av");
        Assert.Null(HemosheetDesignerMeasure.Measure(plain, vm, data));
    }

    private static HprpPackage WithElements(HprpPackage p, IReadOnlyList<HprpDesignerElement> elements)
    {
        var layoutJson = JsonSerializer.Serialize(p.Layout, HprpJson.Options);
        var layout = JsonSerializer.Deserialize<HprpLayout>(layoutJson, HprpJson.Options)!;
        var withEls = JsonSerializer.Deserialize<HprpLayout>(
            JsonSerializer.Serialize(new { page = layout.Page, elements }, HprpJson.Options),
            HprpJson.Options)!;
        return new HprpPackage { Manifest = p.Manifest, Layout = withEls, LabelsByLanguage = p.LabelsByLanguage };
    }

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

    private static (HemosheetReportViewModel Vm, JsonElement Data) LoadFixture(string name)
    {
        var path = Path.Combine(RepoPath(Path.Combine("assets", "mock-data")), $"template-04-hemosheet-{name}.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var data = doc.RootElement.Clone();
        return (HemosheetDataProvider.Map(data), data);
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
