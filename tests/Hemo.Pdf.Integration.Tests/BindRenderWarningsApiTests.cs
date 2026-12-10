using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using UglyToad.PdfPig;

namespace Hemo.Pdf.Integration.Tests;

/// <summary>
/// Review fix 2: <c>POST /api/hprp/preview</c> reports binds that are not in the data ("bind-missing") and
/// data-grid width lists that do not match the columns, in <c>X-Hprp-Render-Warning-Count</c> / <c>-Warnings</c>.
/// The shipped designer reports must stay clean against their own samples.
/// </summary>
public class BindRenderWarningsApiTests : IClassFixture<PdfApiWebApplicationFactory>
{
    private static int _user;
    private readonly PdfApiWebApplicationFactory _factory;

    public BindRenderWarningsApiTests(PdfApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("clinical-06-medication")]
    [InlineData("clinical-07-lab")]
    [InlineData("clinical-10-patient-data")]
    [InlineData("clinical-11-admission")]
    [InlineData("clinical-12-education-th")]
    [InlineData("clinical-14-mar-month")]
    [InlineData("clinical-15-hd-summary")]
    [InlineData("clinical-16-adequacy-summary")]
    public async Task ShippedReports_HaveNoBindWarnings_AgainstTheirSample(string templateId)
    {
        var client = Client();
        var sample = JsonNode.Parse(await client.GetStringAsync($"/api/hprp/packages/{templateId}/sample-data"))!;
        var (status, _, list) = await Preview(client, new JsonObject { ["templateId"] = templateId, ["data"] = sample.DeepClone() });

        Assert.Equal(HttpStatusCode.OK, status);
        var bad = list.Where(w => w?["kind"]?.GetValue<string>() is "bind-missing" or "column-widths-mismatch").ToList();
        Assert.True(bad.Count == 0, $"{templateId}: {new JsonArray(bad.Select(b => b!.DeepClone()).ToArray()).ToJsonString()}");
    }

    [Fact]
    public async Task TypoBind_AndShortColumnWidths_AreReported()
    {
        const string templateId = "clinical-10-patient-data";
        var client = Client();
        var package = JsonNode.Parse(await client.GetStringAsync($"/api/hprp/packages/{templateId}"))!;
        var sample = JsonNode.Parse(await client.GetStringAsync($"/api/hprp/packages/{templateId}/sample-data"))!;
        package.AsObject().Remove("sample");
        var body = package["layout"]!["elements"]!.AsArray().First(e => e!["id"]!.GetValue<string>() == "body-frame")!["children"]!.AsArray();
        var address = body.First(e => e!["id"]!.GetValue<string>() == "address")!;
        address["segments"]!.AsArray().Add(new JsonObject { ["kind"] = "text", ["label"] = "Phone", ["bind"] = "$.demographics.telephon", ["flex"] = 1 });
        var grid = body.First(e => e!["id"]!.GetValue<string>() == "access-grid")!;
        grid["chrome"]!["columnWidths"] = new JsonArray("2.2", "1.4", "1.4", "2", "2.2");

        var (status, count, list) = await Preview(client, new JsonObject
        {
            ["templateId"] = templateId,
            ["package"] = package.DeepClone(),
            ["data"] = sample.DeepClone(),
        });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(count >= 2, $"count {count}");
        var missing = Assert.Single(list, w => w?["kind"]?.GetValue<string>() == "bind-missing");
        Assert.Equal("address", missing!["element"]!.GetValue<string>());
        Assert.Equal("$.demographics.telephon", missing["text"]!.GetValue<string>());
        var widths = Assert.Single(list, w => w?["kind"]?.GetValue<string>() == "column-widths-mismatch");
        Assert.Equal("access-grid", widths!["element"]!.GetValue<string>());
        Assert.Equal("5 widths for 6 columns", widths["text"]!.GetValue<string>());

        // A wrong grid bind ("Missing data-grid bind" on the page) is a warning too.
        grid["bindRows"] = "$.rowz";
        var (_, _, list2) = await Preview(client, new JsonObject
        {
            ["templateId"] = templateId,
            ["package"] = package.DeepClone(),
            ["data"] = sample.DeepClone(),
        });
        Assert.Contains(list2, w => w?["kind"]?.GetValue<string>() == "bind-missing" && w["text"]?.GetValue<string>() == "$.rowz");
    }

    /// <summary>Review fix 4: a field-row segment with <c>format: date:be</c> prints the Buddhist year.</summary>
    [Fact]
    public async Task SegmentFormat_DateBe_PrintsBuddhistYear()
    {
        const string templateId = "clinical-10-patient-data";
        var client = Client();
        var package = JsonNode.Parse(await client.GetStringAsync($"/api/hprp/packages/{templateId}"))!;
        var sample = JsonNode.Parse(await client.GetStringAsync($"/api/hprp/packages/{templateId}/sample-data"))!;
        package.AsObject().Remove("sample");
        var birth = sample["demographics"]!["birthDate"]!.GetValue<string>();
        Assert.Equal("15/03/1971", birth);
        var body = package["layout"]!["elements"]!.AsArray().First(e => e!["id"]!.GetValue<string>() == "body-frame")!["children"]!.AsArray();
        var segment = body.SelectMany(e => e!["segments"] is JsonArray a ? a : new JsonArray())
            .First(s => s!["bind"]?.GetValue<string>() == "$.demographics.birthDate")!;
        segment["format"] = "date:be:d MMMM yyyy";

        var response = await client.PostAsync("/api/hprp/preview", new StringContent(
            new JsonObject { ["templateId"] = templateId, ["package"] = package.DeepClone(), ["data"] = sample.DeepClone() }.ToJsonString(),
            Encoding.UTF8,
            "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = PdfDocument.Open(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        var text = string.Concat(doc.GetPages().Select(p => p.Text));
        Assert.Contains("2514", text);
        Assert.DoesNotContain("15/03/1971", text);
    }

    private static async Task<(HttpStatusCode Status, int Count, List<JsonNode?> List)> Preview(HttpClient client, JsonObject body)
    {
        var response = await client.PostAsync("/api/hprp/preview", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"));
        await response.Content.ReadAsByteArrayAsync();
        var count = response.Headers.TryGetValues("X-Hprp-Render-Warning-Count", out var v) ? int.Parse(v.First(), CultureInfo.InvariantCulture) : 0;
        var raw = response.Headers.TryGetValues("X-Hprp-Render-Warnings", out var d) ? d.First() : "[]";
        return (response.StatusCode, count, JsonNode.Parse(raw)!.AsArray().ToList());
    }

    private HttpClient Client()
    {
        var client = _factory.CreateClient();
        var n = Interlocked.Increment(ref _user);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", $"dev:bindwarn{n}");
        return client;
    }
}
