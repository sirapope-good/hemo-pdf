using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hemo.Pdf.Application.Hprp.Studio;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Library;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// HEM-1074 pre-staging: Studio "Add Field row" defaults. Runs tests/js/hprp-studio-field-row-defaults.test.js and
/// checks the segments Studio inserts on clinical-03 (no clinical-10 demographics.* in the schema) against the C#
/// strict bind validator (live BE schema and local fallback) and the package validator.
/// </summary>
public class HprpStudioFieldRowDefaultsTests
{
    private const string Script = "hprp-studio-field-row-defaults.test.js";

    [Fact]
    public void FieldRowDefaults_NodeSuite_Passes()
    {
        var (code, stdout, stderr) = RunNode();
        Assert.True(code == 0, stdout + "\n" + stderr);
        Assert.Contains("7/7 passed", stdout);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewFieldRow_OnClinical03Hemosheet_HasZeroUnknownBinds_AndIsValid(bool live)
    {
        var (code, json, stderr) = RunNode("--emit-unbound");
        Assert.True(code == 0, stderr);
        var segments = JsonNode.Parse(json)!.AsArray();
        Assert.Equal(2, segments.Count);

        var dir = Path.Combine(HprpTestAssets.TemplatesRoot(), "reports", ClinicalReportCatalog.HemodialysisRecord, "variants", "default-designer");
        var layoutNode = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, HprpPackageReader.LayoutFileName)))!.AsObject();
        layoutNode["elements"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "frow_qa",
            ["type"] = "field-row",
            ["band"] = "content",
            ["place"] = "below",
            ["box"] = new JsonObject { ["xMm"] = 0, ["yMm"] = 0, ["wMm"] = 206, ["hMm"] = 7 },
            ["segments"] = segments.DeepClone(),
            ["chrome"] = new JsonObject { ["border"] = "thin", ["headerFill"] = "#ffffff", ["fontSize"] = 8 },
        });
        var layout = JsonSerializer.Deserialize<HprpLayout>(layoutNode.ToJsonString(), HprpJson.Options)!;
        var manifest = JsonSerializer.Deserialize<HprpManifest>(File.ReadAllText(Path.Combine(dir, HprpPackageReader.ManifestFileName)), HprpJson.Options)!;

        var catalog = await Catalog(live);
        Assert.True(catalog.Authoritative);
        var report = HprpSchemaBindValidator.Validate(layout, catalog);
        Assert.True(report.Issues.Count == 0, string.Join("\n", report.Issues.Select(i => i.MessageTh)));
        Assert.DoesNotContain(HprpSchemaBindValidator.CollectBinds(layout.Elements), b => b.Where.StartsWith("frow_qa", StringComparison.Ordinal));

        // The old hardcoded clinical-10 binds were the bug: strict publish rejected them on clinical-03.
        Assert.True(catalog.Check("$.demographics.gender").IsProblem);
        Assert.True(catalog.Check("$.demographics.birthDate").IsProblem);

        var validation = HprpValidator.Validate(manifest, layout);
        Assert.True(validation.IsValid, string.Join("\n", validation.Errors));
    }

    private static Task<HprpSchemaCatalog> Catalog(bool live)
    {
        var (client, fake) = FakeSchemaClient.Create();
        if (live)
            fake.Handler = (_, _, _) => SchemaTestKit.BackendFixture();
        return SchemaTestKit.Bridge(client, serverFetch: live)
            .GetCatalogAsync(new HprpLiveSchemaRequest { TenantCode = "qa", Sample = SchemaTestKit.Sample("default-designer") }, CancellationToken.None);
    }

    private static (int Code, string Stdout, string Stderr) RunNode(string args = "")
    {
        var script = SchemaTestKit.RepoPath("tests", "js", Script);
        Assert.True(File.Exists(script), script);
        var psi = new ProcessStartInfo("node", "\"" + script + "\" " + args)
        {
            WorkingDirectory = SchemaTestKit.RepoPath(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
        };
        using var p = Process.Start(psi);
        Assert.NotNull(p);
        var stdout = p!.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        Assert.True(p.WaitForExit(120_000), "node test timed out");
        return (p.ExitCode, stdout, stderr);
    }
}
