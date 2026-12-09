using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hemo.Pdf.Integration.Tests;

/// <summary>Phase 3 Studio home API: me, overview, blank/duplicate, enablement matrix (enforced on generate), tenants.</summary>
public class HprpStudioHomeApiTests : IClassFixture<TemplateDbPdfApiWebApplicationFactory>
{
    private readonly TemplateDbPdfApiWebApplicationFactory _factory;

    public HprpStudioHomeApiTests(TemplateDbPdfApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Me_ReportsAdminFlag()
    {
        var admin = await Client("dev:alice", "hosp-a").GetFromJsonAsync<JsonObject>("/api/hprp/me");
        Assert.True(admin!["isAdmin"]!.GetValue<bool>());
        Assert.Equal("alice", admin["user"]!.GetValue<string>());
        Assert.True(admin["templateDb"]!.GetValue<bool>());
        Assert.True(admin["writeEnabled"]!.GetValue<bool>());

        var viewer = await Client("dev-viewer", "hosp-a").GetFromJsonAsync<JsonObject>("/api/hprp/me");
        Assert.False(viewer!["isAdmin"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Blank_CreatesDesignerTemplate_WithDbSample_ThatPreviews()
    {
        var admin = Client("dev:alice", "hosp-a");
        var viewer = Client("dev-viewer", "hosp-a");
        var body = new { templateId = "api-blank", displayName = "ฟอร์มใหม่", orientation = "portrait" };

        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync("/api/hprp/templates/blank", body)).StatusCode);

        var created = await admin.PostAsJsonAsync("/api/hprp/templates/blank", body);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var result = await created.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("sample-only", result!["dataSource"]!.GetValue<string>());
        Assert.False(result["enabledByDefault"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/hprp/templates/blank", body)).StatusCode);

        var overview = await viewer.GetFromJsonAsync<JsonArray>("/api/hprp/overview");
        var row = overview!.Single(r => r!["id"]!.GetValue<string>() == "api-blank")!;
        Assert.Equal("new", row["kind"]!.GetValue<string>());
        Assert.Equal("alice", row["lastRevision"]!["createdBy"]!.GetValue<string>());

        var package = await viewer.GetFromJsonAsync<JsonObject>("/api/hprp/packages/api-blank");
        Assert.Equal("designer", package!["manifest"]!["layoutMode"]!.GetValue<string>());

        var sample = await viewer.GetFromJsonAsync<JsonObject>("/api/hprp/packages/api-blank/sample-data");
        Assert.Equal("ฟอร์มใหม่", sample!["title"]!.GetValue<string>());
        var samples = await viewer.GetFromJsonAsync<JsonArray>("/api/hprp/packages/api-blank/samples");
        Assert.Single(samples!);
        var schema = await viewer.GetFromJsonAsync<JsonObject>("/api/hprp/packages/api-blank/schema");
        Assert.True(schema!["derivedFromSample"]!.GetValue<bool>());

        // Studio preview renders it from the DB sample (no sample.json on disk).
        var preview = await admin.PostAsJsonAsync("/api/hprp/preview", new { templateId = "api-blank" });
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var pdf = await preview.Content.ReadAsByteArrayAsync();
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));

        // Saving from the editor (no sample in the body) keeps the sample.
        package["manifest"]!["displayName"] = "ฟอร์มใหม่ 2";
        var put = await admin.PutAsync("/api/hprp/packages/api-blank", Json(package));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal("ฟอร์มใหม่", (await viewer.GetFromJsonAsync<JsonObject>("/api/hprp/packages/api-blank/sample-data"))!["title"]!.GetValue<string>());

        var sources = await viewer.GetFromJsonAsync<JsonArray>("/api/hprp/templates/data-sources");
        Assert.Contains(sources!, s => s!["templateId"]?.GetValue<string>() == "clinical-10-patient-data");
    }

    [Fact]
    public async Task Duplicate_Then_Conflict()
    {
        var admin = Client("dev:alice", "hosp-a");
        var dup = await admin.PostAsJsonAsync("/api/hprp/templates/clinical-10-patient-data/duplicate", new { newTemplateId = "api-dup" });
        Assert.Equal(HttpStatusCode.OK, dup.StatusCode);
        Assert.Equal("report:clinical-10-patient-data", (await dup.Content.ReadFromJsonAsync<JsonObject>())!["dataSource"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PostAsJsonAsync("/api/hprp/templates/clinical-10-patient-data/duplicate", new { newTemplateId = "api-dup" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.PostAsJsonAsync("/api/hprp/templates/nope/duplicate", new { newTemplateId = "api-dup-2" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Client("dev-viewer", "hosp-a").PostAsJsonAsync("/api/hprp/templates/clinical-10-patient-data/duplicate", new { newTemplateId = "api-dup-3" })).StatusCode);
    }

    [Fact]
    public async Task Enablement_Matrix_IsEnforcedOnGenerateAndMenu()
    {
        const string id = "clinical-07-lab";
        var admin = Client("dev:alice", "hosp-a");
        var viewer = Client("dev-viewer", "hosp-en");

        Assert.Equal(HttpStatusCode.OK, (await Generate("hosp-en", id)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewer.PutAsJsonAsync($"/api/hprp/enablement/{id}?tenant=hosp-en", new { enabled = false })).StatusCode);
        var off = await admin.PutAsJsonAsync($"/api/hprp/enablement/{id}?tenant=hosp-en", new { enabled = false, note = "pilot off" });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await Generate("hosp-en", id)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Generate("hosp-other", id)).StatusCode);

        var menu = await viewer.GetFromJsonAsync<JsonArray>("/api/report-catalog?menuOnly=true");
        Assert.DoesNotContain(menu!, i => i!["id"]!.GetValue<string>() == id);
        var all = await viewer.GetFromJsonAsync<JsonArray>("/api/report-catalog");
        Assert.False(all!.Single(i => i!["id"]!.GetValue<string>() == id)!["enabled"]!.GetValue<bool>());

        var matrix = await viewer.GetFromJsonAsync<JsonObject>("/api/hprp/enablement");
        Assert.Contains(matrix!["tenants"]!.AsArray(), t => t!["tenantCode"]!.GetValue<string>() == "hosp-en");
        var row = matrix["templates"]!.AsArray().Single(r => r!["id"]!.GetValue<string>() == id)!;
        Assert.False(row["tenants"]!["hosp-en"]!["enabled"]!.GetValue<bool>());
        Assert.Equal("tenant", row["tenants"]!["hosp-en"]!["source"]!.GetValue<string>());
        Assert.True(row["default"]!["enabled"]!.GetValue<bool>());

        var log = await viewer.GetFromJsonAsync<JsonArray>($"/api/hprp/enablement/log?templateId={id}");
        Assert.Equal("pilot off", log![0]!["note"]!.GetValue<string>());

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/hprp/enablement/{id}?tenant=hosp-en", new { enabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Generate("hosp-en", id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.PutAsJsonAsync("/api/hprp/enablement/no-such-template", new { enabled = true })).StatusCode);
    }

    [Fact]
    public async Task Tenants_ManualAddAndRemove()
    {
        var admin = Client("dev:alice", "hosp-a");
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Client("dev-viewer", "hosp-a").PostAsJsonAsync("/api/hprp/tenants", new { tenantCode = "hosp-x" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/api/hprp/tenants", new { tenantCode = "hosp-x", displayName = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/hprp/tenants", new { tenantCode = "Bad Code" })).StatusCode);

        var tenants = await admin.GetFromJsonAsync<JsonArray>("/api/hprp/tenants");
        Assert.Contains(tenants!, t => t!["tenantCode"]!.GetValue<string>() == "hosp-x");
        Assert.Contains(tenants!, t => t!["tenantCode"]!.GetValue<string>() == "tenant-demo-a");

        // Phase 7: HemoAdmin master list is off unless HemoPdf:HemoAdmin:BaseUrl is set.
        using (var raw = await admin.GetAsync("/api/hprp/tenants"))
            Assert.Equal("off", Assert.Single(raw.Headers.GetValues("X-Hprp-Tenant-Master")));

        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync("/api/hprp/tenants/hosp-x")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync("/api/hprp/tenants/hosp-x")).StatusCode);
    }

    private async Task<HttpResponseMessage> Generate(string tenant, string templateId)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/pdf/generate")
        {
            Content = JsonContent.Create(new
            {
                reportTemplateId = templateId,
                tenantCode = tenant,
                entityId = "e1",
                data = new { patientName = "A" },
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "dev");
        request.Headers.Add("X-Tenant-Code", tenant);
        return await _factory.CreateClient().SendAsync(request);
    }

    private HttpClient Client(string token, string? tenant)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (tenant is not null)
            client.DefaultRequestHeaders.Add("X-Tenant-Code", tenant);
        return client;
    }

    private static StringContent Json(JsonNode node) =>
        new(node.ToJsonString(), Encoding.UTF8, "application/json");
}
