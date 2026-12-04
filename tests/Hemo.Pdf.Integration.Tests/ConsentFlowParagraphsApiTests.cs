using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;

namespace Hemo.Pdf.Integration.Tests;

/// <summary>
/// Phase 5: consent forms (clinical-08 TH / clinical-09 EN) print every body paragraph.
/// Before, two fixed narrative boxes dropped item 3, item 6 and the closing line of the shipped
/// sample; now one <c>flowParagraphs</c> body continues on the next page.
/// </summary>
public class ConsentFlowParagraphsApiTests : IClassFixture<PdfApiWebApplicationFactory>
{
    private const string Thai = " ผู้ป่วยมีอาการเหนื่อยหอบหลังฟอกเลือดแพทย์สั่งปรับยาและนัดติดตามอาการในสัปดาห์ถัดไป";
    private const string Latin = " Patient reported dyspnea after dialysis; physician adjusted dose and scheduled follow-up next week";
    private static int _user;
    private readonly PdfApiWebApplicationFactory _factory;

    public ConsentFlowParagraphsApiTests(PdfApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("clinical-08-consent-th", "base")]
    [InlineData("clinical-08-consent-th", "long")]
    [InlineData("clinical-09-consent-en", "base")]
    [InlineData("clinical-09-consent-en", "long")]
    public async Task Consent_PrintsEveryParagraph_WithoutRenderWarnings(string templateId, string scenario)
    {
        var client = Client();
        var sample = JsonNode.Parse(await client.GetStringAsync($"/api/hprp/packages/{templateId}/sample-data"))!;
        var paragraphs = sample["bodyParagraphs"]!.AsArray();
        Assert.True(paragraphs.Count >= 15);
        if (scenario == "long")
        {
            var extra = templateId.EndsWith("-th", StringComparison.Ordinal) ? Thai : Latin;
            foreach (var p in paragraphs)
                p!["text"] = p["text"]!.GetValue<string>() + extra + extra;
            for (var i = 0; i < 4; i++)
                paragraphs.Add(new JsonObject { ["text"] = $"{7 + i}." + extra + extra + extra, ["sub"] = false });
        }

        var body = new JsonObject { ["templateId"] = templateId, ["variant"] = "default", ["data"] = sample.DeepClone() };
        var response = await client.PostAsync("/api/hprp/preview", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"));
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var warnings = response.Headers.TryGetValues("X-Hprp-Render-Warning-Count", out var v) ? int.Parse(v.First(), CultureInfo.InvariantCulture) : 0;
        var detail = response.Headers.TryGetValues("X-Hprp-Render-Warnings", out var d) ? d.First() : "";
        Assert.True(warnings == 0, $"{templateId}.{scenario}: {warnings} render warnings {detail}");

        using var doc = PdfDocument.Open(new MemoryStream(bytes));
        Assert.True(doc.NumberOfPages >= 2);
        var text = Norm(string.Concat(doc.GetPages().Select(page => page.Text)));
        var missing = paragraphs
            .Select((p, i) => (i, t: Norm(p!["text"]!.GetValue<string>())))
            .Where(x => !text.Contains(x.t, StringComparison.Ordinal))
            .Select(x => x.i + 1)
            .ToList();
        Assert.True(missing.Count == 0, $"{templateId}.{scenario}: paragraphs not printed: {string.Join(",", missing)}");
    }

    /// <summary>
    /// Compare on base letters only: PDF text extraction reorders Thai marks and splits ligatures,
    /// and line breaks / ZWSP never matter for "was this paragraph printed".
    /// </summary>
    private static string Norm(string s) =>
        Regex.Replace(s.Normalize(NormalizationForm.FormKC), "[^\u0E01-\u0E2E0-9A-Za-z]", "");

    private HttpClient Client()
    {
        var client = _factory.CreateClient();
        var n = Interlocked.Increment(ref _user);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", $"dev:consent{n}");
        client.DefaultRequestHeaders.Add("X-Tenant-Code", "tenant-demo-a");
        return client;
    }
}
