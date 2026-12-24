using System.Text.Json;
using Hemo.Pdf.Application.Hprp.Studio;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Library;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// HEM-1074 Phase 2: strict bind validation. The shipped clinical-03 variants must produce zero false positives
/// against both the live BE schema (fixture) and the local model fallback; invented paths / [name=] keys fail.
/// </summary>
public class HprpSchemaBindValidatorTests
{
    public static IEnumerable<object[]> Variants() =>
        new[] { "default", "default-designer", "thaiur", "thaiur-designer", "rama", "rama-designer" }
            .SelectMany(v => new[] { new object[] { v, true }, new object[] { v, false } });

    private static HprpLayout Layout(string variant)
    {
        var dir = Path.Combine(HprpTestAssets.TemplatesRoot(), "reports", ClinicalReportCatalog.HemodialysisRecord, "variants", variant);
        return JsonSerializer.Deserialize<HprpLayout>(File.ReadAllText(Path.Combine(dir, HprpPackageReader.LayoutFileName)), HprpJson.Options)!;
    }

    private static Task<HprpSchemaCatalog> Catalog(bool live, string? variant = null)
    {
        var (client, fake) = FakeSchemaClient.Create();
        if (live)
            fake.Handler = (_, _, _) => SchemaTestKit.BackendFixture();
        return SchemaTestKit.Bridge(client, serverFetch: live)
            .GetCatalogAsync(new HprpLiveSchemaRequest { TenantCode = "qa", Sample = SchemaTestKit.Sample(variant) }, CancellationToken.None);
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task ShippedClinical03Variants_HaveNoUnknownBinds(string variant, bool live)
    {
        var catalog = await Catalog(live, variant);
        Assert.True(catalog.Authoritative);
        Assert.Equal(live ? "backend-live" : "local-model-fallback", catalog.Source);

        var report = HprpSchemaBindValidator.Validate(Layout(variant), catalog);

        Assert.True(report.Issues.Count == 0,
            variant + (live ? " (live)" : " (fallback)") + ":\n" + string.Join("\n", report.Issues.Select(i => i.MessageTh)));
        if (variant is "default-designer" or "thaiur-designer")
            Assert.True(report.Checked > 20, variant + " checked " + report.Checked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AcceptsBackendArrayNamedAndComputedPaths(bool live)
    {
        var catalog = await Catalog(live);
        foreach (var bind in new[]
                 {
                     "patient.name", "$.patient.hn", "dialysisRecords", "dialysisRecords[0].bps", "dialysisRecords[].note",
                     "dialysisRecords.length", "defaultForm.header.title", "PATIENT.NAME",
                 })
        {
            var r = catalog.Check(bind);
            Assert.True(r.Status == HprpSchemaBindStatus.Ok, bind + " -> " + r.Status + " " + r.Message);
        }

        Assert.Equal(HprpSchemaBindStatus.NotChecked, catalog.Check("$branding.logo").Status);
    }

    [Fact]
    public async Task Live_AcceptsKnownAssessmentKeys_RejectsUnknownOnes()
    {
        var catalog = await Catalog(live: true);
        Assert.Equal(HprpSchemaBindStatus.Ok, catalog.Check("assessments.pre[name=edema].checked").Status);
        Assert.Equal(HprpSchemaBindStatus.Ok, catalog.Check("assessments.pre[name=pale|fever].checked").Status);
        Assert.Equal(HprpSchemaBindStatus.UnknownKey, catalog.Check("assessments.pre[name=fever].checked").Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsInventedPaths(bool live)
    {
        var catalog = await Catalog(live);
        foreach (var bind in new[] { "patient.nickname", "dialysisRecords[].pulse", "noSuchRoot", "patient.name.first" })
            Assert.True(catalog.Check(bind).IsProblem, bind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ComputedNamedArrays_ValidateTheirFixedKeys(bool live)
    {
        var (client, fake) = FakeSchemaClient.Create();
        if (live)
            fake.Handler = (_, _, _) => SchemaTestKit.BackendFixture();
        var schema = await SchemaTestKit.Bridge(client, serverFetch: live)
            .GetHemosheetSchemaAsync(new HprpLiveSchemaRequest { TenantCode = "qa", Sample = SchemaTestKit.Sample() }, CancellationToken.None);
        var named = SchemaTestKit.Flat(schema["fields"]).First(f =>
            ((string?)f["path"])?.StartsWith("thaiur.", StringComparison.Ordinal) == true && f["dynamicKeys"] is System.Text.Json.Nodes.JsonArray { Count: > 0 });
        var path = (string)named["path"]!;
        var key = (string)named["dynamicKeys"]![0]!;
        var catalog = HprpSchemaCatalog.FromSchema(JsonSerializer.SerializeToElement(schema));

        Assert.Equal(HprpSchemaBindStatus.Ok, catalog.Check(path + "[name=" + key + "].name").Status);
        Assert.Equal(HprpSchemaBindStatus.UnknownKey, catalog.Check(path + "[name=zzz-not-a-key].name").Status);
    }

    [Fact]
    public void EmptyComputedArray_HasOpenItems_BackendArrayStaysStrict()
    {
        using var doc = JsonDocument.Parse("""
            {"source":"backend-live","authoritative":true,"fields":[
              {"path":"defaultForm","kind":"object","origin":"computed","children":[
                {"path":"defaultForm.dialysis","kind":"object","origin":"computed","children":[
                  {"path":"defaultForm.dialysis.hdRows","type":"array","kind":"array","origin":"computed"}]}]},
              {"path":"tags","type":"array","kind":"array","origin":"backend"}
            ]}
            """);
        var catalog = HprpSchemaCatalog.FromSchema(doc.RootElement);
        Assert.Equal(HprpSchemaBindStatus.Ok, catalog.Check("defaultForm.dialysis.hdRows[].c0").Status);
        Assert.Equal(HprpSchemaBindStatus.Unknown, catalog.Check("tags[].c0").Status);
        Assert.Equal(HprpSchemaBindStatus.Unknown, catalog.Check("defaultForm.dialysis.nope").Status);
    }

    [Fact]
    public async Task Validate_ReportsEveryBindLocation_AndSkipsIntentionalBlanks()
    {
        var catalog = await Catalog(live: true);
        var layout = JsonSerializer.Deserialize<HprpLayout>("""
            {"elements":[
              {"id":"t1","type":"box-text","bind":"patient.nickname","items":[{"bind":"assessments.pre[name=fever].checked","bind2":"patient.name"}]},
              {"id":"g1","type":"group","children":[{"id":"c1","type":"config-table","bindRows":"dialysisRecords",
                "bindings":[{"path":"dialysisRecords[].bps","column":"bps"},{"path":"dialysisRecords[].pulse","column":"p"},{"column":"x"}]}]},
              {"id":"b1","type":"box-text","bind":"defaultForm.blank"},
              {"id":"b2","type":"box-text","bind":"thaiur.__blank"}
            ]}
            """, HprpJson.Options)!;

        var report = HprpSchemaBindValidator.Validate(layout, catalog);

        Assert.Equal(
            new[] { "assessments.pre[name=fever].checked", "dialysisRecords[].pulse", "patient.nickname" },
            report.Issues.Select(i => i.Bind).OrderBy(b => b, StringComparer.Ordinal).ToArray());
        Assert.Contains(report.Issues, i => i.Where.StartsWith("c1.bindings[1]", StringComparison.Ordinal));
        Assert.Contains(report.Issues, i => i.Status == HprpSchemaBindStatus.UnknownKey && i.MessageTh.Contains("[name="));
    }
}
