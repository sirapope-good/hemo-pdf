using System.Text.Json;
using System.Text.Json.Nodes;
using Hemo.Pdf.Core.Context;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Layouts.Template04_Hemosheet;
using Hemo.Pdf.Layouts.Template04_Hemosheet.ThaiUr;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// qe11: designer primitives used by the thaiur-designer element layout. Behaviour is driven by
/// element / segment properties (never by element ids), so the tests render the seed layout with a
/// property changed and compare glyph / rule positions.
/// </summary>
public class Qe11DesignerPrimitiveTests
{
    private const string TemplateId = "clinical-03-hemodialysis-record";

    static Qe11DesignerPrimitiveTests() => QuestPDF.Settings.License = LicenseType.Community;

    private sealed record Glyph(string Text, double Left, double Bottom, double Right);
    private sealed record Rule(double Left, double Top, double Width, double Height)
    {
        public bool Vertical => Width < 1.5 && Height > 1.5;
        public bool Horizontal => Height < 1.5 && Width > 1.5;
    }

    // ---------- time format ----------

    [Theory]
    [InlineData("2026-06-24T06:27:00", "time", "06:27")]
    [InlineData("2026-06-24T06:27:00Z", "time:HH:mm", "06:27")]
    [InlineData("2026-06-24T16:05:00+07:00", "time", "16:05")]
    [InlineData("6:05", "time:H:mm", "6:05")]
    [InlineData("06:05:33", "TIME", "06:05")]
    [InlineData("not a time", "time", "not a time")]
    public void TimeFormat_PrintsClockTime(string value, string format, string expected) =>
        Assert.Equal(expected, HprpBindFormat.Apply(value, format));

    // ---------- seed uses properties ----------

    [Fact]
    public void ChromeMerge_KeepsVAlign()
    {
        // qe11 phase 2/F: freedom paging merges the element chrome over the preset chrome; vAlign was dropped.
        var merged = HprpChrome.Merge(new HprpChrome { VAlign = "middle" }, new HprpChrome { Border = "thin" });
        Assert.Equal("middle", merged!.VAlign);
        Assert.Equal("bottom", HprpChrome.Merge(new HprpChrome { VAlign = "middle" }, new HprpChrome { VAlign = "bottom" })!.VAlign);
    }

    [Fact]
    public void Seed_ExpressesThaiUrStylingAsProperties()
    {
        var layout = LoadLayout();
        var diag = Find(layout, "el-hdr-diag");
        Assert.Equal(2, Segments(diag).Count(s => s["dividerBefore"]?.GetValue<bool>() == true));
        Assert.Equal("thin", Find(layout, "el-pain")["chrome"]!["borderBottom"]!.GetValue<string>());
        Assert.Equal("vertical", Find(layout, "el-foot-med")["chrome"]!["rowBorders"]!.GetValue<string>());
        Assert.All(Segments(Find(layout, "el-foot-pv")).Where(s => s["bind"]?.GetValue<string>()?.StartsWith("thaiur.footer.post") == true),
            s => Assert.True(s["labelAuto"]?.GetValue<bool>()));
        Assert.True(HprpValidator.Validate(LoadPackage(layout)).IsValid);
    }

    [Fact]
    public void Validator_RejectsUnknownBorderBottomAndRowBorders()
    {
        var layout = LoadLayout();
        Find(layout, "el-pain")["chrome"]!["borderBottom"] = "thick";
        Find(layout, "el-foot-med")["chrome"]!["rowBorders"] = "diagonal";
        var result = HprpValidator.Validate(LoadPackage(layout));
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("borderBottom"));
        Assert.Contains(result.Errors, e => e.Contains("rowBorders"));
    }

    // ---------- row groups / nesting ----------

    [Fact]
    public void Seed_HasRowGroups_AndThreeGroupLevels()
    {
        var layout = LoadLayout();
        var rowGroups = Walk(layout["elements"]!.AsArray()).Where(e =>
            e["type"]?.GetValue<string>() == "group" && e["direction"]?.GetValue<string>() == "row").ToList();
        Assert.Contains(rowGroups, g => g["id"]!.GetValue<string>() == "el-pre-cols");
        Assert.True(MaxGroupDepth(layout["elements"]!.AsArray(), 0) >= 3,
            "footer nests groups three levels deep (el-foot-right > el-foot-notes > el-foot-noterow-*)");
    }

    [Fact]
    public void RowGroup_PlacesChildrenSideBySide()
    {
        var pdf = Render(LoadLayout(), "thaiur");
        var bw = Word(pdf, "BW", maxLeft: 250);
        var preWeight = Word(pdf, "Pre", near: bw, leftOfNear: true);
        var machine = Word(pdf, "Machine");
        // Weights column sits right of the vitals column, inside the same top band row.
        var bp = Word(pdf, "BP", maxLeft: 20);
        Assert.True(preWeight.Left > bp.Left + 100, $"Pre BW {preWeight.Left} should be right of BP {bp.Left}");
        Assert.True(machine.Left > preWeight.Left + 50);
        Assert.True(Math.Abs(machine.Bottom - bp.Bottom) < 20, "Machine is in the same top band");
    }

    [Fact]
    public void NestedOmit_DropsEmptyNoteRows()
    {
        var layout = LoadLayout();
        Assert.Equal("thaiur.footer.note3", Find(layout, "el-foot-noterow-2")["omitWhenEmpty"]?.GetValue<string>());
        Assert.Equal("thaiur.footer.note4", Find(layout, "el-foot-noterow-3")["omitWhenEmpty"]?.GetValue<string>());

        var withNotes = Render(layout, "thaiur");
        Assert.Contains(withNotes.Glyphs, g => g.Text == "Pre" && withNotes.Glyphs.Any(h => h.Text == "HD" && Math.Abs(h.Bottom - g.Bottom) < 1 && h.Left > 230 && h.Left < 250));

        // Same element layout with the omit flags removed keeps the empty note rows 3 / 4.
        var kept = LoadLayout();
        Find(kept, "el-foot-noterow-2").Remove("omitWhenEmpty");
        Find(kept, "el-foot-noterow-3").Remove("omitWhenEmpty");
        var keptPdf = Render(kept, "thaiur");
        static int NoteRules(Pdf pdf) => pdf.Rules.Count(r => r.Horizontal && r.Left > 218 && r.Left < 224 && r.Top > 640 && r.Top < 745);
        Assert.True(NoteRules(keptPdf) > NoteRules(withNotes),
            $"kept rows {NoteRules(keptPdf)} should draw more note rules than omitted {NoteRules(withNotes)}");
    }

    // ---------- segment / chrome properties ----------

    [Fact]
    public void SegmentPadLeft_MovesOnlyThatSegment()
    {
        var layout = LoadLayout();
        var before = Render(layout, "thaiur");
        var bpRow = Find(layout, "el-bp");
        var seg = Segments(bpRow)[0];
        // Effective indent before: segment.padLeftPt, else chrome.padLeftPt.
        var effective = seg["padLeftPt"]?.GetValue<double>() ?? bpRow["chrome"]?["padLeftPt"]?.GetValue<double>() ?? 0;
        seg["padLeftPt"] = effective + 5;
        var after = Render(layout, "thaiur");
        var b0 = Word(before, "BP", maxLeft: 20);
        var b1 = Word(after, "BP", maxLeft: 20);
        Assert.Equal(5, b1.Left - b0.Left, 1);
        // Other rows keep their position.
        Assert.Equal(Word(before, "PR", maxLeft: 20).Left, Word(after, "PR", maxLeft: 20).Left, 2);
        // Renaming the element keeps the property working.
        bpRow["id"] = "renamed-bp-row";
        var renamed = Word(Render(layout, "thaiur"), "BP", maxLeft: 20);
        Assert.Equal(b1.Left, renamed.Left, 2);
    }

    [Fact]
    public void ChromePadRight_ShrinksRightAlignedText()
    {
        var layout = LoadLayout();
        var sign = Find(layout, "el-foot-notesign-0");
        var before = Render(layout, "thaiur");
        var s0 = before.Glyphs.Where(g => g.Text == "Somchai").OrderBy(g => g.Left).Last();
        Segments(sign)[0]["padRightPt"] = 11;
        var after = Render(layout, "thaiur");
        var s1 = after.Glyphs.Where(g => g.Text == "Somchai").OrderBy(g => g.Left).Last();
        Assert.Equal(-10, s1.Right - s0.Right, 1);
    }

    [Fact]
    public void EmptyText_PrintsPlaceholderForEmptyValue()
    {
        var layout = LoadLayout();
        var pdf = Render(layout, "thaiur");
        var dx = Word(pdf, "Diagnosis");
        Assert.Contains(pdf.Glyphs, g => g.Text == "-" && Math.Abs(g.Bottom - dx.Bottom) < 1 && g.Left > dx.Right && g.Left < dx.Right + 20);
        var value = Segments(Find(layout, "el-hdr-diag"))[1];
        value.Remove("emptyText");
        var without = Render(layout, "thaiur");
        Assert.DoesNotContain(without.Glyphs, g => g.Text == "-" && Math.Abs(g.Bottom - dx.Bottom) < 1 && g.Left > dx.Right && g.Left < dx.Right + 20);
    }

    [Fact]
    public void LabelAuto_RemovesTrailingLabelSpaceWidth()
    {
        var layout = LoadLayout();
        var with = Render(layout, "thaiur");
        foreach (var s in Segments(Find(layout, "el-foot-pv")))
            s.Remove("labelAuto");
        var without = Render(layout, "thaiur");
        // PdfPig joins "BP" and "133/67" into one word when they touch; compare letter origins of the value.
        var pvY = Word(with, "Vital").Bottom;
        var v0 = Letter(with, '1', left: 270, bottom: pvY);
        var v1 = Letter(without, '1', left: 270, bottom: pvY);
        Assert.True(v1 - v0 > 1.0, $"single run value {v1} should start after the label space vs {v0}");
    }

    [Fact]
    public void DividerBefore_DrawsFullHeightVerticalRule()
    {
        var layout = LoadLayout();
        var with = Render(layout, "thaiur");
        foreach (var s in Segments(Find(layout, "el-hdr-diag")))
            s.Remove("dividerBefore");
        var without = Render(layout, "thaiur");
        int Count(Pdf pdf) => pdf.Rules.Count(r => r.Vertical && r.Top > 60 && r.Top < 75 && r.Height > 12 && r.Left > 300);
        Assert.Equal(Count(without) + 2, Count(with));
    }

    [Fact]
    public void BorderBottom_DrawsRuleUnderRow()
    {
        var layout = LoadLayout();
        var with = Render(layout, "thaiur");
        Find(layout, "el-pain")["chrome"]!.AsObject().Remove("borderBottom");
        var without = Render(layout, "thaiur");
        var pain = Word(with, "Pain", maxLeft: 30);
        var top = 842 - pain.Bottom;
        int Count(Pdf pdf) => pdf.Rules.Count(r => r.Horizontal && r.Left < 10 && r.Width > 90 && r.Width < 170 && r.Top > top && r.Top < top + 14);
        Assert.Equal(1, Count(with));
        Assert.Equal(0, Count(without));
    }

    [Fact]
    public void RowBordersVertical_RemovesHorizontalRulesBetweenRows()
    {
        var layout = LoadLayout();
        var with = Render(layout, "thaiur");
        Find(layout, "el-foot-med")["chrome"]!.AsObject().Remove("rowBorders");
        var without = Render(layout, "thaiur");
        int Count(Pdf pdf) => pdf.Rules.Count(r => r.Horizontal && r.Left > 335 && r.Left < 345 && r.Top > 565 && r.Top < 600);
        Assert.True(Count(without) > Count(with), $"full borders {Count(without)} vs vertical only {Count(with)}");
    }

    [Fact]
    public void ColumnWidthsMm_FixesColumnPositions()
    {
        var layout = LoadLayout();
        var before = Render(layout, "thaiur");
        var med = Find(layout, "el-foot-med")["chrome"]!.AsObject();
        med["columnWidthsMm"] = new JsonArray("*", "30", "14");
        var after = Render(layout, "thaiur");
        var header = Word(before, "Name/Dose/Route");
        var t0 = Word(before, "Time", minLeft: 495, near: header);
        var t1 = Word(after, "Time", minLeft: 440, near: header);
        Assert.True(t1.Left < t0.Left - 15, $"wider Time column should start further left: {t0.Left} -> {t1.Left}");
    }

    [Fact]
    public void CheckboxFirst_DrawsCheckboxBeforeLabel()
    {
        var layout = LoadLayout();
        var mode = Segments(Find(layout, "el-rx-mode"))[0];
        Assert.True(mode["checkboxFirst"]?.GetValue<bool>());
        var before = Render(layout, "thaiur");
        mode["checkboxFirst"] = false;
        var after = Render(layout, "thaiur");
        var hd0 = Word(before, "HD", minLeft: 380, maxLeft: 500);
        var hd1 = Word(after, "HD", minLeft: 380, maxLeft: 500);
        Assert.True(hd1.Left < hd0.Left - 4, $"label-first HD {hd1.Left} should be left of checkbox-first HD {hd0.Left}");
    }

    [Fact]
    public void TextVAlignBaseline_MovesVitalTextUp()
    {
        var layout = LoadLayout();
        var with = Render(layout, "thaiur");
        Find(layout, "el-pr")["chrome"]!.AsObject().Remove("textVAlign");
        var without = Render(layout, "thaiur");
        var p0 = Word(with, "PR");
        var p1 = Word(without, "PR");
        // PDF y grows upwards: baseline alignment sits higher.
        Assert.True(p0.Bottom - p1.Bottom > 2, $"baseline {p0.Bottom} vs default {p1.Bottom}");
    }

    [Fact]
    public void RowsFromBind_SizesTableFromData()
    {
        var layout = LoadLayout();
        var med = Find(layout, "el-foot-med");
        Assert.Equal("thaiur.footer.medicines", med["chrome"]!["rowsFromBind"]!.GetValue<string>());
        var (vm, data) = LoadFixture("thaiur");
        var plan = ThaiUrHemosheetForm.PlanDesigner(LoadPackage(layout), vm, data);
        Assert.NotEmpty(plan.Content);
    }

    [Fact]
    public void DialysisUnitsHeader_UsesUnitsHeaderStyle()
    {
        var layout = LoadLayout();
        var styles = Walk(layout["elements"]!.AsArray())
            .Where(e => e["type"]?.GetValue<string>() == "config-table")
            .Select(e => e["chrome"]?["headerStyle"]?.GetValue<string>())
            .ToList();
        Assert.Contains("dialysis-units", styles);
    }

    [Fact]
    public void PageNumberNone_DropsAutomaticPageNumber()
    {
        var layout = LoadLayout();
        // phase 3: the seed prints the page number like the C# ThaiUR form (designer parity), so "none" is set here.
        Assert.Equal("auto", layout["page"]!["pageNumber"]!.GetValue<string>());
        layout["page"]!["pageNumber"] = "none";
        var without = Render(layout, "thaiur");
        Assert.DoesNotContain(without.Glyphs, g => g.Text == "/" && g.Bottom < 30);
        layout["page"]!.AsObject().Remove("pageNumber");
        var auto = Render(layout, "thaiur");
        Assert.Contains(auto.Glyphs, g => g.Text == "/" && g.Bottom < 30);
    }

    [Fact]
    public void ColumnCenter_CentresMedicationTimeValues()
    {
        var layout = LoadLayout();
        var cols = Find(layout, "el-foot-med")["tablePreset"]!["columns"]!.AsArray();
        var time = cols.Select(c => c!.AsObject()).First(c => c["id"]!.GetValue<string>() == "time");
        Assert.True(time["center"]?.GetValue<bool>());
    }

    [Fact]
    public void Validator_RejectsUnknownPageNumber()
    {
        var layout = LoadLayout();
        layout["page"]!["pageNumber"] = "roman";
        var result = HprpValidator.Validate(LoadPackage(layout));
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("pageNumber"));
    }

    // ---------- helpers ----------

    private sealed record Pdf(List<Glyph> Glyphs, List<Rule> Rules, List<(string Value, double Left, double Bottom)> Letters);

    private static Glyph Word(Pdf pdf, string text, double minLeft = 0, Glyph? near = null, double maxLeft = double.MaxValue, bool leftOfNear = false)
    {
        var hits = pdf.Glyphs.Where(g => g.Text == text && g.Left >= minLeft && g.Left <= maxLeft);
        if (near is not null)
            hits = hits.Where(g => Math.Abs(g.Bottom - near.Bottom) < 1 && (leftOfNear ? g.Left <= near.Left : g.Left >= near.Left));
        return hits.OrderBy(g => g.Bottom is var b ? -b : 0).ThenBy(g => g.Left).First();
    }

    private static Glyph ValueAfter(Pdf pdf, string text, double minTopFromTop)
    {
        // Glyphs of the value; PDF bottom coordinate grows upwards, so minTopFromTop is a top-down y.
        return pdf.Glyphs.Where(g => g.Text == text && 842 - g.Bottom > minTopFromTop - 20 && 842 - g.Bottom < minTopFromTop + 20)
            .OrderBy(g => g.Left).First();
    }

    private static double Letter(Pdf pdf, char c, double left, double bottom)
    {
        var hits = pdf.Letters.Where(l => l.Value == c.ToString() && Math.Abs(l.Left - left) < 15 && Math.Abs(l.Bottom - bottom) < 2)
            .OrderBy(l => l.Left).ToList();
        Assert.NotEmpty(hits);
        return hits[0].Left;
    }

    private static Pdf Render(JsonObject layout, string fixture)
    {
        var package = LoadPackage(layout);
        var (vm, data) = LoadFixture(fixture);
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
        var page = doc.GetPage(1);
        var glyphs = page.GetWords().Select(w => new Glyph(w.Text, w.BoundingBox.Left, w.BoundingBox.Bottom, w.BoundingBox.Right)).ToList();
        var rules = new List<Rule>();
        foreach (var path in page.Paths)
        {
            if (!path.IsFilled)
                continue;
            foreach (var sub in path)
            {
                var r = sub.GetBoundingRectangle();
                if (r is null)
                    continue;
                var rect = r.Value;
                rules.Add(new Rule(rect.Left, 842 - rect.Top, rect.Width, rect.Height));
            }
        }

        var letters = page.Letters.Select(l => (l.Value, l.BoundingBox.Left, l.BoundingBox.Bottom)).ToList();
        return new Pdf(glyphs, rules, letters);
    }

    private static JsonObject LoadLayout()
    {
        var dir = VariantDir();
        return JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "layout.json")))!.AsObject();
    }

    private static HprpPackage LoadPackage(JsonObject layout)
    {
        var dir = VariantDir();
        return new HprpPackage
        {
            Manifest = JsonSerializer.Deserialize<HprpManifest>(File.ReadAllText(Path.Combine(dir, "manifest.json")), HprpJson.Options)!,
            Layout = JsonSerializer.Deserialize<HprpLayout>(layout.ToJsonString(), HprpJson.Options)!,
        };
    }

    private static string VariantDir() =>
        Path.Combine(RepoRoot(), "assets", "templates", "reports", TemplateId, "variants", "thaiur-designer");

    private static JsonObject Find(JsonObject layout, string id) =>
        Walk(layout["elements"]!.AsArray()).First(e => e["id"]?.GetValue<string>() == id);

    private static List<JsonObject> Segments(JsonObject element) =>
        element["segments"]!.AsArray().Select(s => s!.AsObject()).ToList();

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

    private static int MaxGroupDepth(JsonArray elements, int depth)
    {
        var max = depth;
        foreach (var node in elements)
        {
            var e = node!.AsObject();
            var d = e["type"]?.GetValue<string>() == "group" ? depth + 1 : depth;
            max = Math.Max(max, d);
            if (e["children"] is JsonArray kids)
                max = Math.Max(max, MaxGroupDepth(kids, d));
        }

        return max;
    }

    private static (HemosheetReportViewModel Vm, JsonElement Data) LoadFixture(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "assets", "mock-data", $"template-04-hemosheet-{name}.json")));
        var data = doc.RootElement.Clone();
        return (HemosheetDataProvider.Map(data), data);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Hemo.Pdf.sln")))
            dir = dir.Parent;
        return dir!.FullName;
    }
}

