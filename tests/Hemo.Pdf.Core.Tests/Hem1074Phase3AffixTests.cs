using System.Text.Json;
using System.Text.Json.Nodes;
using Hemo.Pdf.Core.Context;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Layouts.Header;
using Hemo.Pdf.Layouts.Template04_Hemosheet;
using Hemo.Pdf.Layouts.Template04_Hemosheet.ThaiUr;
using QuestPDF.Infrastructure;
using UglyToad.PdfPig;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// HEM-1074 Phase 3: declarative prefix / suffix (box-text, box-text item, field-row segment, config-table binding),
/// table binding emptyText, and named column bindings on raw BE arrays (dialysisRecords / medicineRecords) — no
/// C# computed field and no c0..cN positional columns needed.
/// </summary>
public class Hem1074Phase3AffixTests
{
    private const string TemplateId = "clinical-03-hemodialysis-record";

    static Hem1074Phase3AffixTests() => QuestPDF.Settings.License = LicenseType.Community;

    // ---------- HprpBindFormat.Affix ----------

    [Theory]
    [InlineData("46.9", null, " Kg", "46.9 Kg")]
    [InlineData("46.9", "W ", " Kg", "W 46.9 Kg")]
    [InlineData("46.9", null, null, "46.9")]
    [InlineData("", null, " Kg", "")]
    [InlineData("   ", "W ", " Kg", "   ")]
    [InlineData(null, "W ", " Kg", null)]
    public void Affix_WrapsOnlyNonEmptyValues(string? value, string? prefix, string? suffix, string? expected) =>
        Assert.Equal(expected, HprpBindFormat.Affix(value, prefix, suffix));

    [Fact]
    public void Affix_Properties_RoundTripAndStayOutOfJsonWhenUnset()
    {
        var el = JsonSerializer.Deserialize<HprpDesignerElement>(
            """{"id":"w","type":"box-text","bind":"dehydration.preWeight","suffix":" Kg","prefix":"W "}""", HprpJson.Options)!;
        Assert.Equal(" Kg", el.Suffix);
        Assert.Equal("W ", el.Prefix);
        Assert.Equal(" Kg", el.WithChrome(null).Suffix);

        var plain = JsonSerializer.Serialize(new HprpTableBinding { Path = "a[].b", Column = "b" }, HprpJson.Options);
        Assert.DoesNotContain("prefix", plain);
        Assert.DoesNotContain("suffix", plain);
        Assert.DoesNotContain("emptyText", plain);
    }

    // ---------- box-text ----------

    [Fact]
    public void BoxText_Suffix_OnBoundValue_NotOnBlankOrFallbackText()
    {
        var data = Data("""{"dehydration":{"preWeight":46.9,"postWeight":null}}""");
        Assert.Equal("46.9 Kg", ConfigurableBoxTextComposer.ResolveText(Box("""{"bind":"dehydration.preWeight","suffix":" Kg"}"""), data));
        Assert.Equal("W 46.9 Kg", ConfigurableBoxTextComposer.ResolveText(Box("""{"bind":"dehydration.preWeight","prefix":"W ","suffix":" Kg"}"""), data));
        // null bound value: nothing printed — no dangling " Kg"
        Assert.Equal("", ConfigurableBoxTextComposer.ResolveText(Box("""{"bind":"dehydration.postWeight","suffix":" Kg"}"""), data));
        Assert.Equal("", ConfigurableBoxTextComposer.ResolveText(Box("""{"bind":"dehydration.missing","suffix":" Kg"}"""), data));
        // fallback text of a bound box is printed as-is
        Assert.Equal("-", ConfigurableBoxTextComposer.ResolveText(Box("""{"bind":"dehydration.postWeight","text":"-","suffix":" Kg"}"""), data));
        // static (unbound) text is the value itself
        Assert.Equal("Unit A", ConfigurableBoxTextComposer.ResolveText(Box("""{"text":"Unit","suffix":" A"}"""), data));
        // format first, then suffix
        Assert.Equal("24/06/2569 (BE)", ConfigurableBoxTextComposer.ResolveText(
            Box("""{"bind":"d","format":"date:be","suffix":" (BE)"}"""), Data("""{"d":"2026-06-24"}""")));
        // no prefix / suffix: unchanged behaviour
        Assert.Equal("46.9", ConfigurableBoxTextComposer.ResolveText(Box("""{"bind":"dehydration.preWeight"}"""), data));
    }

    [Fact]
    public void BoxTextItems_Suffix_OnEachNonEmptyValue()
    {
        var data = Data("""{"dehydration":{"preWeight":46.9,"postWeight":45.4,"lastPostWeight":null}}""");
        var item = Item("""{"label":"Pre","bind":"dehydration.preWeight","label2":"Post","bind2":"dehydration.postWeight","suffix":" Kg"}""");
        Assert.Equal("Pre 46.9 Kg Post 45.4 Kg", ConfigurableBoxTextComposer.FormatItemPlain(item, data));
        var blank = Item("""{"label":"Last","bind":"dehydration.lastPostWeight","suffix":" Kg"}""");
        Assert.Equal("Last", ConfigurableBoxTextComposer.FormatItemPlain(blank, data));
    }

    // ---------- field-row ----------

    [Fact]
    public void FieldRow_Suffix_OnBoundValue_NotOnBlank()
    {
        var data = Data("""{"dehydration":{"preWeight":46.9,"postWeight":null}}""");
        Assert.Equal("46.9 Kg", ConfigurableFieldRowComposer.ResolveSegmentValue(Seg("""{"bind":"dehydration.preWeight","suffix":" Kg"}"""), data));
        Assert.Equal("BW 46.9 Kg", ConfigurableFieldRowComposer.ResolveSegmentValue(Seg("""{"bind":"dehydration.preWeight","prefix":"BW ","suffix":" Kg"}"""), data));
        Assert.True(string.IsNullOrWhiteSpace(ConfigurableFieldRowComposer.ResolveSegmentValue(
            Seg("""{"bind":"dehydration.postWeight","suffix":" Kg","emptyText":"-"}"""), data)));
        Assert.Equal("n/a", ConfigurableFieldRowComposer.ResolveSegmentValue(Seg("""{"bind":"dehydration.postWeight","text":"n/a","suffix":" Kg"}"""), data));
        Assert.Equal("06:27 น.", ConfigurableFieldRowComposer.ResolveSegmentValue(
            Seg("""{"bind":"t","format":"time:HH:mm","suffix":" น."}"""), Data("""{"t":"2026-06-24T06:27:00Z"}""")));
    }

    // ---------- config-table (model) ----------

    [Fact]
    public void Table_NamedColumns_OnRawDialysisRecords_FormatSuffixEmptyText()
    {
        var data = Data("""
            {"dialysisRecords":[
              {"timestamp":"2026-06-24T06:27:00Z","bps":124,"bpd":64,"bfr":248,"note":"ok"},
              {"timestamp":"2026-06-24T06:57:00Z","bps":136,"bpd":55,"bfr":null,"note":null}
            ]}
            """);
        var preset = Freedom(4, "time", "bps", "bfr", "note");
        var bindings = new List<HprpTableBinding>
        {
            new() { Path = "dialysisRecords[].timestamp", Column = "time", Context = HprpTableBindingContexts.FreedomRow, Format = "time:HH:mm" },
            new() { Path = "dialysisRecords[].bps", Column = "bps", Context = HprpTableBindingContexts.FreedomRow, Prefix = "S ", Suffix = " mmHg" },
            new() { Path = "dialysisRecords[].bfr", Column = "bfr", Context = HprpTableBindingContexts.FreedomRow, Suffix = " ml/min", EmptyText = "-" },
            new() { Path = "dialysisRecords[].note", Column = "note", Context = HprpTableBindingContexts.FreedomRow },
        };
        var model = HprpTableLayoutEngine.Build(preset, bindings, new Dictionary<string, string>(), data, 40f);
        var rows = model.Rows.Select(r => r.Cells.Select(c => c.Text).ToArray()).ToList();
        Assert.Equal(4, rows.Count);
        Assert.Equal(new[] { "06:27", "S 124 mmHg", "248 ml/min", "ok" }, rows[0]);
        // null bfr: emptyText "-" without the unit; null note stays blank
        Assert.Equal(new[] { "06:57", "S 136 mmHg", "-", " " }, rows[1]);
        // slots past the end of the array: blank (no emptyText, no suffix)
        Assert.Equal(new[] { " ", " ", " ", " " }, rows[2]);
        Assert.Equal(new[] { " ", " ", " ", " " }, rows[3]);
    }

    [Fact]
    public void Table_NamedColumns_OnRawMedicineRecords()
    {
        var data = Data("""{"medicineRecords":[{"timestamp":"2026-06-24T08:15:00","medicineName":"Heparin","quantity":500,"route":"IV"}]}""");
        var preset = Freedom(2, "medicineName", "quantity", "time");
        var bindings = new List<HprpTableBinding>
        {
            new() { Path = "medicineRecords[].medicineName", Column = "medicineName", Context = HprpTableBindingContexts.FreedomRow },
            new() { Path = "medicineRecords[].quantity", Column = "quantity", Context = HprpTableBindingContexts.FreedomRow, Suffix = " unit" },
            new() { Path = "$.medicineRecords[].timestamp", Column = "time", Context = HprpTableBindingContexts.FreedomRow, Format = "time" },
        };
        var model = HprpTableLayoutEngine.Build(preset, bindings, new Dictionary<string, string>(), data, 20f);
        Assert.Equal(new[] { "Heparin", "500 unit", "08:15" }, model.Rows[0].Cells.Select(c => c.Text));
        Assert.Equal(new[] { " ", " ", " " }, model.Rows[1].Cells.Select(c => c.Text));
    }

    [Fact]
    public void Table_PositionalBindings_WithoutNewProperties_Unchanged()
    {
        var data = Data("""{"defaultForm":{"dialysis":{"hdRows":[{"c0":"2026-06-24T06:27:00Z","c1":"124/64"},{"c0":"","c1":null}]}}}""");
        var preset = Freedom(2, "c0", "c1");
        var bindings = new List<HprpTableBinding>
        {
            new() { Path = "defaultForm.dialysis.hdRows[].c0", Column = "c0", Context = HprpTableBindingContexts.FreedomRow, Format = "time:HH:mm" },
            new() { Path = "defaultForm.dialysis.hdRows[].c1", Column = "c1", Context = HprpTableBindingContexts.FreedomRow },
        };
        var model = HprpTableLayoutEngine.Build(preset, bindings, new Dictionary<string, string>(), data, 20f);
        Assert.Equal(new[] { "06:27", "124/64" }, model.Rows[0].Cells.Select(c => c.Text));
        Assert.Equal(new[] { " ", " " }, model.Rows[1].Cells.Select(c => c.Text));
    }

    // ---------- PDF (thaiur-designer seed with elements re-bound to raw BE fields) ----------

    [Fact]
    public void Pdf_PrefixSuffix_BoxTextFieldRowAndMedicineTable_PrintOnlyAroundValues()
    {
        var layout = LoadLayout();
        var box = Walk(layout["elements"]!.AsArray()).First(e => Type(e) == "box-text" && e["items"] is null && e["bind"] is not null
            && !(e["format"]?.GetValue<string>() ?? "").StartsWith("image", StringComparison.OrdinalIgnoreCase));
        box["bind"] = "dehydration.flushNssTotal";
        box["suffix"] = " BoxKg";
        box.Remove("text");

        var rows = Walk(layout["elements"]!.AsArray()).Where(e => Type(e) == "field-row").ToList();
        var segs = rows.SelectMany(r => r["segments"]!.AsArray().Select(s => s!.AsObject()))
            .Where(s => (s["kind"]?.GetValue<string>() ?? "text") == "text" && s["bind"] is not null && s["labelAuto"] is null)
            .Take(2).ToList();
        Assert.Equal(2, segs.Count);
        segs[0]["bind"] = "dehydration.ufGoal";
        segs[0]["format"] = null;
        segs[0]["suffix"] = " SegMl";
        segs[0].Remove("text");
        segs[1]["bind"] = "dehydration.qaPhase3Missing";
        segs[1]["format"] = null;
        segs[1]["emptyText"] = "-";
        segs[1]["suffix"] = " Dangle";
        segs[1].Remove("text");

        var med = Walk(layout["elements"]!.AsArray()).First(e => e["id"]?.GetValue<string>() == "el-foot-med");
        med["bindRows"] = "medicineRecords";
        if (med["chrome"] is JsonObject mc && mc["rowsFromBind"] is not null)
            mc["rowsFromBind"] = "medicineRecords";
        med["bindings"] = JsonNode.Parse("""
            [
              {"path":"medicineRecords[].medicineName","column":"name","context":"freedom-row","suffix":" TblDose"},
              {"path":"medicineRecords[].timestamp","column":"time","context":"freedom-row","format":"time:HH:mm"},
              {"path":"medicineRecords[].quantity","column":"sign","context":"freedom-row","suffix":" TblMg","emptyText":"-"}
            ]
            """);

        var data = Fixture("thaiur", d =>
        {
            d["dehydration"]!["flushNssTotal"] = 713.5;
            d["dehydration"]!["ufGoal"] = 2.6;
            d["medicineRecords"] = JsonNode.Parse("""
                [
                  {"timestamp":"2026-06-24T08:15:00","medicineName":"QaHeparin","quantity":500,"route":"IV"},
                  {"timestamp":"2026-06-24T09:40:00","medicineName":"QaEpo","quantity":null,"route":"SC"}
                ]
                """);
        });
        var words = RenderWords(layout, data);

        Assert.True(Adjacent(words, "713.5", "BoxKg"), Dump(words));
        Assert.True(Adjacent(words, "2.6", "SegMl"), Dump(words));
        Assert.DoesNotContain("Dangle", words);
        Assert.True(Adjacent(words, "QaHeparin", "TblDose"), Dump(words));
        Assert.True(Adjacent(words, "QaEpo", "TblDose"), Dump(words));
        Assert.Contains("08:15", words);
        Assert.Contains("09:40", words);
        Assert.True(Adjacent(words, "500", "TblMg"), Dump(words));
        Assert.Single(words, w => w == "TblMg");
    }

    [Fact]
    public void Pdf_NamedColumns_OnRawDialysisRecords_FormatAndSuffix()
    {
        var layout = LoadLayout();
        var med = Walk(layout["elements"]!.AsArray()).First(e => e["id"]?.GetValue<string>() == "el-foot-med");
        med["bindRows"] = "dialysisRecords";
        if (med["chrome"] is JsonObject mc && mc["rowsFromBind"] is not null)
            mc["rowsFromBind"] = "dialysisRecords";
        var preset = med["tablePreset"]!.AsObject();
        preset["columns"] = JsonNode.Parse("""
            [
              {"id":"timestamp","title":"QaTime","weight":1,"center":true},
              {"id":"bps","title":"QaSBP","weight":1,"center":true},
              {"id":"bfr","title":"QaBFR","weight":1,"center":true}
            ]
            """);
        med["bindings"] = JsonNode.Parse("""
            [
              {"path":"dialysisRecords[].timestamp","column":"timestamp","context":"freedom-row","format":"time:HH:mm"},
              {"path":"dialysisRecords[].bps","column":"bps","context":"freedom-row","suffix":" QaMm"},
              {"path":"dialysisRecords[].bfr","column":"bfr","context":"freedom-row","suffix":" Qf","emptyText":"-"}
            ]
            """);
        var data = Fixture("thaiur", d =>
        {
            d["dialysisRecords"] = JsonNode.Parse("""
                [
                  {"timestamp":"2026-06-24T10:11:00Z","bps":171,"bpd":64,"bfr":263},
                  {"timestamp":"2026-06-24T10:41:00Z","bps":172,"bpd":55,"bfr":null}
                ]
                """);
        });
        var words = RenderWords(layout, data);
        Assert.Contains("QaSBP", words);
        Assert.Contains("10:11", words);
        Assert.Contains("10:41", words);
        Assert.True(Adjacent(words, "171", "QaMm"), Dump(words));
        Assert.True(Adjacent(words, "172", "QaMm"), Dump(words));
        Assert.True(Adjacent(words, "263", "Qf"), Dump(words));
        Assert.Single(words, w => w == "Qf");
    }

    // ---------- helpers ----------

    private static ResolvedTablePreset Freedom(int rows, params string[] columns) => HprpTablePresetResolver.Resolve(new HprpTablePreset
    {
        Id = "qa-phase3",
        RowMode = HprpTableRowModes.Freedom,
        FreedomRowCount = rows,
        Columns = columns.Select(c => new HprpTableColumnDef { Id = c, Title = c }).ToList(),
    });

    private static JsonElement? Data(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static HprpDesignerElement Box(string json)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        node["id"] = "qa-box";
        node["type"] = "box-text";
        return JsonSerializer.Deserialize<HprpDesignerElement>(node.ToJsonString(), HprpJson.Options)!;
    }

    private static HprpBoxTextItem Item(string json) => JsonSerializer.Deserialize<HprpBoxTextItem>(json, HprpJson.Options)!;

    private static HprpFieldRowSegment Seg(string json) => JsonSerializer.Deserialize<HprpFieldRowSegment>(json, HprpJson.Options)!;

    private static string Type(JsonObject e) => e["type"]?.GetValue<string>() ?? "";

    private static bool Adjacent(IReadOnlyList<string> words, string a, string b)
    {
        for (var i = 0; i + 1 < words.Count; i++)
            if (words[i] == a && words[i + 1] == b)
                return true;
        return false;
    }

    private static string Dump(IReadOnlyList<string> words) => string.Join(" ", words);

    private static List<string> RenderWords(JsonObject layout, JsonElement data)
    {
        var dir = VariantDir();
        var package = new HprpPackage
        {
            Manifest = JsonSerializer.Deserialize<HprpManifest>(File.ReadAllText(Path.Combine(dir, "manifest.json")), HprpJson.Options)!,
            Layout = JsonSerializer.Deserialize<HprpLayout>(layout.ToJsonString(), HprpJson.Options)!,
        };
        var vm = HemosheetDataProvider.Map(data);
        var ctx = new PdfReportContext
        {
            ReportTemplateId = TemplateId,
            TenantCode = "local",
            Data = data,
            LayoutPackage = package,
        };
        Hemo.Pdf.Rendering.FontRegistration.EnsureRegistered();
        var questLayout = new ThaiUrHemosheetForm().ComposeDesignerPage(vm, ctx, package, () =>
            Hemo.Pdf.Core.Models.DesignerCanvasViewModel.FromPackage(
                package,
                Hemo.Pdf.Sections.ThaiUr.ThaiUrDesignerFields.Enrich(data, vm),
                package.GetLabels(package.Manifest.Language),
                boundModel: vm));
        var bytes = new Hemo.Pdf.Rendering.QuestPdfRenderer().RenderAsync(questLayout, CancellationToken.None).GetAwaiter().GetResult();
        using var doc = PdfDocument.Open(bytes);
        return doc.GetPages().SelectMany(p => p.GetWords().Select(w => w.Text)).ToList();
    }

    private static JsonElement Fixture(string name, Action<JsonObject> edit)
    {
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "assets", "mock-data", $"template-04-hemosheet-{name}.json")))!.AsObject();
        edit(node);
        using var doc = JsonDocument.Parse(node.ToJsonString());
        return doc.RootElement.Clone();
    }

    private static JsonObject LoadLayout() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(VariantDir(), "layout.json")))!.AsObject();

    private static string VariantDir() =>
        Path.Combine(RepoRoot(), "assets", "templates", "reports", TemplateId, "variants", "thaiur-designer");

    private static IEnumerable<JsonObject> Walk(JsonArray elements)
    {
        foreach (var node in elements)
        {
            var e = node!.AsObject();
            yield return e;
            if (e["children"] is JsonArray kids)
                foreach (var k in Walk(kids))
                    yield return k;
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Hemo.Pdf.sln")))
            dir = dir.Parent;
        return dir!.FullName;
    }
}
