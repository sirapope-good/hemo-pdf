using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Hemo.Pdf.Integration.Tests;

/// <summary>
/// Phase 4.6 (S16) long-text fuzz: every shipped template/variant, sample data with every free-text
/// string extended by a long Latin / Thai sentence, through <c>POST /api/hprp/preview</c>.
/// Each case must render (no 500 / layout exception), keep a sane page count, and — for designer
/// layouts, whose fixed boxes cannot grow — report the clamped cells (no silent loss).
/// </summary>
public class HprpLongTextFuzzTests : IClassFixture<PdfApiWebApplicationFactory>
{
    private const string Tenant = "tenant-demo-a";
    private const string Latin = "Patient reported dyspnea after dialysis; physician adjusted dose and scheduled follow-up next week";
    private const string Thai = "ผู้ป่วยมีอาการเหนื่อยหอบหลังฟอกเลือดแพทย์สั่งปรับยาและนัดติดตามอาการในสัปดาห์ถัดไป";
    private static readonly Regex Guid = new("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-", RegexOptions.Compiled);
    private static readonly Regex Code = new("^[A-Za-z][A-Za-z0-9_.-]*$", RegexOptions.Compiled);
    private static readonly string[] SkipKeys = ["logobase64", "signaturebase64", "date", "time", "base64"];
    private static int _user;

    private readonly PdfApiWebApplicationFactory _factory;

    public HprpLongTextFuzzTests(PdfApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    public static IEnumerable<object[]> Templates() =>
        new (string Id, string Variant, bool Designer)[]
        {
            ("clinical-01-hct-epo", "default", true),
            ("clinical-02-epo-drug", "default", true),
            ("clinical-03-hemodialysis-record", "default", false),
            ("clinical-03-hemodialysis-record", "rama", false),
            ("clinical-03-hemodialysis-record", "thaiur", false),
            ("clinical-04-prescription", "default", true),
            ("clinical-05-progress-note", "default", true),
            ("clinical-05-progress-note-checklist", "default", true),
            ("clinical-06-medication", "default", true),
            ("clinical-07-lab", "default", true),
            ("clinical-08-consent-th", "default", true),
            ("clinical-09-consent-en", "default", true),
            ("clinical-10-patient-data", "default", true),
            ("clinical-11-admission", "default", true),
            ("clinical-12-education-th", "default", false),
            ("clinical-13-education-en", "default", false),
            ("clinical-14-mar-month", "default", false),
            ("clinical-15-hd-summary", "default", false),
            ("clinical-16-adequacy-summary", "default", true),
        }.Select(t => new object[] { t.Id, t.Variant, t.Designer });

    [Theory]
    [MemberData(nameof(Templates))]
    public async Task LongText_RendersWithSanePages_AndReportsClamps(string templateId, string variant, bool designer)
    {
        var client = Client();
        var query = variant == "default" ? "" : $"?variant={variant}";
        var sampleResponse = await client.GetAsync($"/api/hprp/packages/{templateId}/sample-data{query}");
        Assert.Equal(HttpStatusCode.OK, sampleResponse.StatusCode);
        var sample = JsonNode.Parse(await sampleResponse.Content.ReadAsStringAsync())!;

        var (basePdf, _) = await Preview(templateId, variant, sample.DeepClone());
        var basePages = CountPages(basePdf);
        Assert.True(basePages >= 1, $"{templateId}.{variant}: base render has no pages");

        foreach (var (name, text) in new[] { ("latin", Latin), ("thai", Thai) })
        {
            var data = Mutate(sample.DeepClone(), text, null)!;
            var (pdf, warnings) = await Preview(templateId, variant, data);
            var pages = CountPages(pdf);
            var maxPages = Math.Max(basePages * 3 + 2, basePages + 8);
            Assert.True(pages >= basePages && pages <= maxPages,
                $"{templateId}.{variant}.{name}: {pages} pages (base {basePages}, max {maxPages})");
            if (designer)
                Assert.True(warnings > 0, $"{templateId}.{variant}.{name}: long text clamped nothing / reported nothing");
        }
    }

    private async Task<(byte[] Pdf, int Warnings)> Preview(string templateId, string variant, JsonNode data)
    {
        var body = new JsonObject { ["templateId"] = templateId, ["variant"] = variant, ["data"] = data };
        var response = await Client().PostAsync(
            "/api/hprp/preview",
            new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"));
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK,
            $"{templateId}.{variant}: {(int)response.StatusCode} {Encoding.UTF8.GetString(bytes.Take(300).ToArray())}");
        Assert.Equal((byte)'%', bytes[0]);
        var count = response.Headers.TryGetValues("X-Hprp-Render-Warning-Count", out var values)
            ? int.Parse(values.First())
            : 0;
        return (bytes, count);
    }

    /// <summary>Rotate dev users: the PdfGeneration limiter is per tenant:user.</summary>
    private HttpClient Client()
    {
        var client = _factory.CreateClient();
        var n = Interlocked.Increment(ref _user);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", $"dev:fuzz{n}");
        client.DefaultRequestHeaders.Add("X-Tenant-Code", Tenant);
        return client;
    }

    private static int CountPages(byte[] pdf) =>
        Regex.Matches(Encoding.Latin1.GetString(pdf), @"/Type\s*/Page(?![s\w])").Count;

    private static JsonNode? Mutate(JsonNode? node, string text, string? key)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var name in obj.Select(p => p.Key).ToList())
                    obj[name] = Mutate(obj[name]?.DeepClone(), text, name);
                return obj;
            case JsonArray arr:
                for (var i = 0; i < arr.Count; i++)
                    arr[i] = Mutate(arr[i]?.DeepClone(), text, key);
                return arr;
            case JsonValue value when value.TryGetValue<string>(out var s):
                var k = (key ?? "").ToLowerInvariant();
                if (s.Length < 3 || char.IsDigit(s[0]) || Guid.IsMatch(s) || Code.IsMatch(s)
                    || k.EndsWith("id", StringComparison.Ordinal) || SkipKeys.Any(x => k.Contains(x, StringComparison.Ordinal)))
                    return node;
                return JsonValue.Create(s + " " + text);
            default:
                return node;
        }
    }
}
