using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using UglyToad.PdfPig;

namespace Hemo.Pdf.Integration.Tests;

/// <summary>
/// Phase 5.1: print path honours <c>layoutContext.reportSettings.pdfLayoutVariant</c>.
/// A tenant override of <c>default-designer</c> drops the fluid-summary section, so the printed text
/// shows which variant really rendered: baseline when the setting is absent / empty / "default" /
/// unknown / mismatching the profile, the designer variant only on an explicit matching opt-in.
/// </summary>
public class HemosheetPdfLayoutVariantApiTests : IClassFixture<TemplateDbPdfApiWebApplicationFactory>
{
    private const string Id = "clinical-03-hemodialysis-record";
    private const string Tenant = "hosp-variant";
    private static int _user;
    private readonly TemplateDbPdfApiWebApplicationFactory _factory;

    public HemosheetPdfLayoutVariantApiTests(TemplateDbPdfApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PdfLayoutVariant_OptsInToDesignerVariant_EverythingElseKeepsTheBaseline()
    {
        var client = Client();
        var package = (await client.GetFromJsonAsync<JsonObject>($"/api/hprp/packages/{Id}?variant=default-designer&scope=file"))!;
        var copy = JsonNode.Parse(package.ToJsonString())!.AsObject();
        var elements = copy["layout"]!["elements"]!.AsArray();
        // HEM-1074 (G): the fluid summary is one element row per mode (hd-fluid-hd / hd-fluid-hdf); drop both.
        var fluid = elements.Where(e => e!["id"]!.GetValue<string>().StartsWith("hd-fluid", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, fluid.Count);
        foreach (var f in fluid)
            elements.Remove(f);
        var put = await client.PutAsync(
            $"/api/hprp/packages/{Id}?variant=default-designer&scope=tenant&tenant={Tenant}",
            new StringContent(copy.ToJsonString(), Encoding.UTF8, "application/json"));
        Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());

        var baseline = await Print(client, variant: null, profile: "Default");
        var baselineText = Text(baseline);
        Assert.Contains("50% Glucose", baselineText, StringComparison.OrdinalIgnoreCase);

        // Not opted in (absent / empty / "default"): identical to the baseline, byte-for-byte text.
        Assert.Equal(baselineText, Text(await Print(client, "", "Default")));
        Assert.Equal(baselineText, Text(await Print(client, "default", "Default")));

        // Opted in, matching profile: the designer variant prints (no fluid-summary section).
        var designerText = Text(await Print(client, "default-designer", "Default"));
        Assert.NotEqual(baselineText, designerText);
        Assert.DoesNotContain("50% Glucose", designerText, StringComparison.OrdinalIgnoreCase);

        // Unknown value, profile mismatch, or a variant without an installed package: baseline.
        Assert.Equal(baselineText, Text(await Print(client, "bogus", "Default")));
        Assert.Equal(baselineText, Text(await Print(client, "thaiur-designer", "Default")));
        Assert.Equal(baselineText, Text(await Print(client, "rama-designer", "Default")));
    }

    [Fact]
    public async Task Templates_ListsDesignerVariants_OnlyUnderTheirOwnRole()
    {
        var client = Client();
        var designer = (await client.GetFromJsonAsync<JsonArray>("/api/templates?role=hemosheetDesignerVariant"))!;
        var variants = designer.Select(i => i!["variant"]!.GetValue<string>()).ToList();
        Assert.Contains("default-designer", variants);
        Assert.Contains("thaiur-designer", variants);
        Assert.All(designer, i => Assert.Equal("hemosheetDesignerVariant", i!["role"]!.GetValue<string>()));

        var profiles = (await client.GetFromJsonAsync<JsonArray>("/api/templates?role=hemosheetLayoutProfile"))!;
        var profileVariants = profiles.Select(i => i!["variant"]!.GetValue<string>()).OrderBy(x => x).ToList();
        Assert.Equal(["default", "rama", "thaiur"], profileVariants);
    }

    private async Task<byte[]> Print(HttpClient client, string? variant, string profile)
    {
        var data = JsonNode.Parse(File.ReadAllText(MockPath()))!.AsObject();
        var context = data["layoutContext"]!.AsObject();
        context["layoutProfile"] = profile;
        var settings = context["reportSettings"]!.AsObject();
        if (variant is not null)
            settings["pdfLayoutVariant"] = variant;

        var response = await client.PostAsJsonAsync("/api/pdf/generate", new
        {
            reportTemplateId = Id,
            tenantCode = Tenant,
            entityId = data["id"]!.GetValue<string>(),
            data,
            signatures = new { isFullySigned = true, signatures = new[] { new { signerName = "Nurse" } } },
        });
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{variant}/{profile}: {response.StatusCode} {Encoding.UTF8.GetString(bytes)[..Math.Min(300, bytes.Length)]}");
        return bytes;
    }

    private static string Text(byte[] pdf)
    {
        using var doc = PdfDocument.Open(new MemoryStream(pdf));
        return string.Concat(doc.GetPages().Select(p => p.Text));
    }

    private HttpClient Client()
    {
        var client = _factory.CreateClient();
        var n = Interlocked.Increment(ref _user);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", $"dev:variant{n}");
        client.DefaultRequestHeaders.Add("X-Tenant-Code", Tenant);
        return client;
    }

    private static string MockPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var file = Path.Combine(dir.FullName, "assets", "mock-data", "template-04-hemosheet-hd-av.json");
            if (File.Exists(file))
                return file;
            dir = dir.Parent;
        }

        throw new FileNotFoundException("hemosheet mock not found");
    }
}
