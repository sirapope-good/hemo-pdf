using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hemo.Pdf.Api;
using Hemo.Pdf.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using UglyToad.PdfPig;

namespace Hemo.Pdf.Integration.Tests;

/// <summary>
/// HEM-1074 Phase 6 (Studio inspector): canvas-vs-PDF overlay image, field descriptions for the
/// picker, and the real-data preview guard.
/// </summary>
public class HprpStudioPhase6ApiTests : IClassFixture<PdfApiWebApplicationFactory>
{
    private const string Clinical01 = "clinical-01-hct-epo";
    private static int _user;
    private readonly PdfApiWebApplicationFactory _factory;

    public HprpStudioPhase6ApiTests(PdfApiWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task PreviewImage_ReturnsPngPageOfTheSampleRender()
    {
        var client = Client(_factory, "tenant-demo-a");
        var response = await client.PostAsync("/api/hprp/preview-image?page=99&dpi=60", Json(new JsonObject { ["templateId"] = Clinical01 }));
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, Encoding.UTF8.GetString(bytes));
        Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, bytes.Take(4).ToArray());
        var pages = int.Parse(response.Headers.GetValues("X-Hprp-Page-Count").Single());
        Assert.True(pages >= 1);
        Assert.Equal(pages.ToString(), response.Headers.GetValues("X-Hprp-Page").Single()); // clamped
        Assert.Equal("60", response.Headers.GetValues("X-Hprp-Dpi").Single());
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());

        // A4 portrait at 60 dpi ≈ 496 x 702 px (PNG IHDR width/height, big-endian).
        var width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
        var height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
        Assert.InRange(width, 480, 720);
        Assert.InRange(height, 480, 720);
    }

    [Fact]
    public async Task PdfPreview_IsUnchangedOutsideImageCapture()
    {
        var client = Client(_factory, "tenant-demo-a");
        var response = await client.PostAsync("/api/hprp/preview", Json(new JsonObject { ["templateId"] = Clinical01 }));
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(bytes, 0, 4));
    }

    [Fact]
    public async Task Schema_HasThaiDescriptionsAndSampleExamples()
    {
        var client = Client(_factory, "tenant-demo-a");
        var json = JsonNode.Parse(await client.GetStringAsync($"/api/hprp/packages/{Clinical01}/schema"))!;
        var fields = Flatten(json["fields"]!.AsArray()).ToList();
        var hn = fields.Single(f => (string?)f["path"] == "header.patient.hn");
        Assert.Contains("HN", (string?)hn["description"]);
        Assert.Equal("6512620", (string?)hn["example"]);
        var months = fields.Single(f => (string?)f["path"] == "months");
        Assert.EndsWith("รายการ", (string?)months["example"]);
        var logo = fields.Single(f => (string?)f["path"] == "header.logoBase64");
        Assert.NotNull(logo);
    }

    [Fact]
    public async Task RealDataPreview_WithoutServerFetch_IsRejectedWithAClearMessage()
    {
        var client = Client(_factory, "tenant-demo-a");
        var body = new JsonObject { ["templateId"] = Clinical01, ["entityId"] = "P-1" };
        var response = await client.PostAsync("/api/hprp/preview", Json(body));
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("UseServerFetch", text);
    }

    internal static IEnumerable<JsonNode> Flatten(JsonArray fields)
    {
        foreach (var f in fields)
        {
            yield return f!;
            if (f!["children"] is JsonArray kids)
            {
                foreach (var k in Flatten(kids))
                    yield return k;
            }
        }
    }

    internal static HttpClient Client<T>(WebApplicationFactory<T> factory, string tenant) where T : class
    {
        var client = factory.CreateClient();
        var n = Interlocked.Increment(ref _user);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", $"dev:p6user{n}");
        client.DefaultRequestHeaders.Add("X-Tenant-Code", tenant);
        return client;
    }

    internal static StringContent Json(JsonNode body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");
}

/// <summary>Real-data preview through server fetch (fake Web.Api client).</summary>
public class HprpStudioRealDataPreviewTests : IClassFixture<ServerFetchPdfApiWebApplicationFactory>
{
    private readonly ServerFetchPdfApiWebApplicationFactory _factory;

    public HprpStudioRealDataPreviewTests(ServerFetchPdfApiWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task RealDataPreview_FetchesForTheRequestTenantWithParameters_AndIgnoresClientData()
    {
        RecordingReportDataClient.Calls.Clear();
        var client = HprpStudioPhase6ApiTests.Client(_factory, "tenant-demo-b");
        var leaked = JsonNode.Parse(File.ReadAllText(SamplePath()))!;
        leaked["header"]!["patient"]!["name"] = "CLIENTDATA-SHOULD-NOT-PRINT";
        var body = new JsonObject
        {
            ["templateId"] = "clinical-01-hct-epo",
            ["entityId"] = "P-42",
            ["parameters"] = new JsonObject { ["year"] = 2025 },
            ["data"] = leaked,
        };

        var response = await client.PostAsync("/api/hprp/preview", HprpStudioPhase6ApiTests.Json(body));
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, Encoding.UTF8.GetString(bytes));
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());

        var call = Assert.Single(RecordingReportDataClient.Calls, c => c.Method == "GetClinical01HctEpoReportDataAsync");
        Assert.Equal("P-42", call.Args[0]);
        Assert.Equal(2025, call.Args[1]);
        Assert.Equal("tenant-demo-b", call.Args[3]);

        using var pdf = PdfDocument.Open(new MemoryStream(bytes));
        var text = string.Concat(pdf.GetPages().Select(p => p.Text));
        Assert.Contains("REALDATA", text);
        Assert.DoesNotContain("CLIENTDATA", text);
    }

    internal static string SamplePath() => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..", "assets", "templates", "reports", "clinical-01-hct-epo", "sample.json"));
}

public sealed class ServerFetchPdfApiWebApplicationFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        string Root(params string[] parts) =>
            Path.GetFullPath(Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", "..", .. parts]));
        builder.UseSetting("HemoPdf:UseMockServices", "true");
        builder.UseSetting("HemoPdf:UseServerFetch", "true");
        builder.UseSetting("HemoPdf:BrandingRootPath", Root("assets", "branding"));
        builder.UseSetting("HemoPdf:TemplatesRootPath", Root("assets", "templates"));
        builder.UseSetting("HemoPdf:CorsOrigins:0", "http://localhost:4200");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IHemosheetReportDataClient>();
            services.AddSingleton(_ => RecordingReportDataClient.Create());
        });
    }
}

/// <summary>Fake Web.Api client: records every call and answers with the clinical-01 sample ("REALDATA" patient).</summary>
public class RecordingReportDataClient : DispatchProxy
{
    public sealed record Call(string Method, object?[] Args);

    public static readonly ConcurrentQueue<Call> Calls = new();

    public static IHemosheetReportDataClient Create() => Create<IHemosheetReportDataClient, RecordingReportDataClient>();

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        Calls.Enqueue(new Call(targetMethod!.Name, args ?? []));
        var sample = JsonNode.Parse(File.ReadAllText(HprpStudioRealDataPreviewTests.SamplePath()))!;
        sample["header"]!["patient"]!["name"] = "REALDATA PATIENT";
        using var doc = JsonDocument.Parse(sample.ToJsonString());
        return Task.FromResult(doc.RootElement.Clone());
    }
}

internal static class ServiceCollectionTestExtensions
{
    public static void RemoveAll<T>(this IServiceCollection services)
    {
        foreach (var d in services.Where(d => d.ServiceType == typeof(T)).ToList())
            services.Remove(d);
    }
}
