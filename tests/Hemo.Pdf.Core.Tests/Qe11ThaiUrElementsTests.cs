using System.Text.Json;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Layouts.Template04_Hemosheet;
using Hemo.Pdf.Layouts.Template04_Hemosheet.ThaiUr;
using Hemo.Pdf.Sections.ThaiUr;

namespace Hemo.Pdf.Core.Tests;

/// <summary>qe11 Phase 1: lookup-by-name binds, computed <c>thaiur</c> fields, element layout planning.</summary>
public class Qe11ThaiUrElementsTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string? Read(string json, string path) => HprpJsonPath.AsString(HprpJsonPath.Select(Json(json), path));

    private const string Assessments = """
        { "assessments": { "pre": [
            { "name": "pain", "checked": true, "text": "2" },
            { "name": "edema", "checked": true },
            { "name": "vas:edema", "checked": false },
            { "name": "dys", "checked": true } ],
          "post": [ { "name": "complication.hypo", "checked": true } ] } }
        """;

    [Theory]
    [InlineData("assessments.pre[name=pain].text", "2")]
    [InlineData("assessments.pre[name=PAIN].checked", "Yes")]
    [InlineData("assessments.pre[name=dyspnea|dys].checked", "Yes")]
    [InlineData("assessments.pre[name=edema].checked", "Yes")]
    [InlineData("assessments.pre[name=vas:edema].checked", "No")]
    [InlineData("$.assessments.post[name=complication.hypo].checked", "Yes")]
    [InlineData("assessments.post[name=hypo].checked", "Yes")]
    [InlineData("assessments.pre[0].name", "pain")]
    [InlineData("assessments.pre.length", "4")]
    public void LookupByName_Resolves(string path, string expected) =>
        Assert.Equal(expected, Read(Assessments, path));

    [Theory]
    [InlineData("assessments.pre[name=nope].checked")]
    [InlineData("assessments.pre[name=as:edema].checked")]
    [InlineData("patient[name=x]")]
    public void LookupByName_NoMatch_IsNull(string path) =>
        Assert.Null(HprpJsonPath.Select(Json(Assessments), path));

    [Fact]
    public void ComputedFields_MatchThaiUrData()
    {
        var path = Path.Combine(RepoRoot(), "assets", "templates", "reports", "clinical-03-hemodialysis-record", "sample.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var data = doc.RootElement.Clone();
        var vm = HemosheetDataProvider.Map(data);
        var t = ThaiUrDesignerFields.Enrich(data).GetProperty("thaiur");

        Assert.Equal(ThaiUrData.Bp(vm.PreVital?.Bps, vm.PreVital?.Bpd), t.GetProperty("vitals").GetProperty("preBp").GetString());
        var w = t.GetProperty("weights");
        Assert.Equal(ThaiUrData.WeightGain(vm), w.GetProperty("weightGain").GetString());
        Assert.Equal(ThaiUrData.WeightLoss(vm), w.GetProperty("weightLoss").GetString());
        Assert.Equal(ThaiUrData.Idwg(vm), w.GetProperty("idwg").GetString());
        Assert.Equal(ThaiUrData.Ml(ThaiUrData.TotalUfMl(vm)), w.GetProperty("targetUf").GetString());
        Assert.Equal(ThaiUrData.Kg(vm.Dehydration.PreWeight), w.GetProperty("preWeight").GetString());
        Assert.Equal(14, t.GetProperty("symptoms").GetArrayLength());

        var enriched = ThaiUrDesignerFields.Enrich(data);
        Assert.Equal("Yes", HprpJsonPath.AsString(HprpJsonPath.Select(enriched, "thaiur.vascular[name=thrill].yesNo")));
        Assert.Equal(
            ThaiUrData.Checked(vm, "No complication") ? "Yes" : "No",
            HprpJsonPath.AsString(HprpJsonPath.Select(enriched, "thaiur.postAssessment.complication[name=nocomplication].yesNo")));
        Assert.Equal(ThaiUrData.NursingPlanRows(vm).Count, t.GetProperty("nursingPlan").GetArrayLength());

        // Original fields untouched.
        Assert.Equal(data.GetProperty("dehydration").GetProperty("preWeight").GetDouble(), enriched.GetProperty("dehydration").GetProperty("preWeight").GetDouble());
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Hemo.Pdf.sln")))
            dir = dir.Parent;
        return dir!.FullName;
    }
}
