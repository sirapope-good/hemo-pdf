using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;

namespace Hemo.Pdf.Integration.Tests;

/// <summary>Phase 4 API: shared library, editor preset routes on the DB, portable .hprp, seed export, validate.</summary>
public class HprpLibraryApiTests : IClassFixture<TemplateDbPdfApiWebApplicationFactory>
{
    private readonly TemplateDbPdfApiWebApplicationFactory _factory;

    public HprpLibraryApiTests(TemplateDbPdfApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Library_Crud_Revisions_Archive_Usage_Categories()
    {
        var admin = Client("dev:alice");
        var viewer = Client("dev-viewer");
        var create = new { kind = "tables", id = "api-lib-t", displayName = "ตาราง API", category = "table" };
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync("/api/hprp/library", create)).StatusCode);
        var created = await admin.PostAsJsonAsync("/api/hprp/library", create);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var dupCreate = await admin.PostAsJsonAsync("/api/hprp/library", create);
        Assert.True(dupCreate.StatusCode == HttpStatusCode.Conflict, await dupCreate.Content.ReadAsStringAsync());

        var detail = await viewer.GetFromJsonAsync<JsonObject>("/api/hprp/library/tables/api-lib-t");
        Assert.Equal("db", detail!["item"]!["layer"]!.GetValue<string>());
        var content = detail["content"]!.AsObject();
        content["columns"]![0]!["title"] = "แก้แล้ว";
        var saved = await admin.PutAsJsonAsync("/api/hprp/library/tables/api-lib-t", new { content, sample = new { rows = new[] { new { a = 1 } } } });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(2, (await saved.Content.ReadFromJsonAsync<JsonObject>())!["revision"]!.GetValue<int>());

        var sample = await viewer.GetAsync("/api/hprp/library/tables/api-lib-t/sample-data");
        Assert.Equal("item", sample.Headers.GetValues("X-Hprp-Sample-Source").Single());
        var fallback = await viewer.GetAsync("/api/hprp/library/headers/clinical-header-thaiur/sample-data");
        Assert.Equal(HttpStatusCode.OK, fallback.StatusCode);

        var revisions = await viewer.GetFromJsonAsync<JsonObject>("/api/hprp/library/tables/api-lib-t/revisions");
        Assert.Equal(2, revisions!["total"]!.GetValue<int>());
        var firstId = revisions["items"]!.AsArray().Last()!["revisionId"]!.GetValue<long>();
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/hprp/library/revisions/{firstId}/revert", new { note = "back" })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/api/hprp/library/tables/api-lib-t/archive", new { })).StatusCode);
        var list = await viewer.GetFromJsonAsync<JsonArray>("/api/hprp/library?kind=tables");
        Assert.DoesNotContain(list!, i => i!["id"]!.GetValue<string>() == "api-lib-t");
        var all = await viewer.GetFromJsonAsync<JsonArray>("/api/hprp/library?kind=tables&includeArchived=true");
        Assert.Contains(all!, i => i!["id"]!.GetValue<string>() == "api-lib-t" && i["status"]!.GetValue<string>() == "archived");
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/api/hprp/library/tables/api-lib-t/restore", new { })).StatusCode);

        var dup = await admin.PostAsJsonAsync("/api/hprp/library/tables/prescription-review-v1/duplicate", new { newId = "api-review-copy" });
        Assert.Equal(HttpStatusCode.OK, dup.StatusCode);
        var usage = await viewer.GetFromJsonAsync<JsonArray>("/api/hprp/library/tables/prescription-review-v1/usage");
        Assert.Contains(usage!, u => u!["templateId"]!.GetValue<string>() == "clinical-04-prescription");

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/api/hprp/library/categories", new { code = "api-cat", displayName = "หมวด API" })).StatusCode);
        var categories = await viewer.GetFromJsonAsync<JsonArray>("/api/hprp/library/categories");
        Assert.Contains(categories!, c => c!["code"]!.GetValue<string>() == "api-cat");
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync("/api/hprp/library/tables/nope-404")).StatusCode);

        var seed = await admin.GetAsync("/api/hprp/library/tables/api-lib-t/seed-export");
        Assert.Equal(HttpStatusCode.OK, seed.StatusCode);
        Assert.Contains("assets/templates/presets/tables/api-lib-t.json", Entries(await seed.Content.ReadAsByteArrayAsync()));
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/hprp/library/tables/api-lib-t/seed-export")).StatusCode);
    }

    [Fact]
    public async Task EditorPresetRoutes_WriteTheSharedLibrary()
    {
        var admin = Client("dev:alice");
        var fragment = new JsonObject
        {
            ["id"] = "api-frag",
            ["displayName"] = "ลายเซ็น API",
            ["elements"] = new JsonArray(new JsonObject
            {
                ["id"] = "sig",
                ["type"] = "box-text",
                ["text"] = "ลงชื่อ",
                ["box"] = new JsonObject { ["xMm"] = 0, ["yMm"] = 0, ["wMm"] = 60, ["hMm"] = 10 },
            }),
        };
        var put = await admin.PutAsync("/api/hprp/presets/fragments/api-frag", Json(fragment));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var body = await put.Content.ReadFromJsonAsync<JsonObject>();
        Assert.StartsWith("library (DB) fragments/api-frag r1", body!["outputPath"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/hprp/presets/fragments/api-frag")).StatusCode);

        fragment["displayName"] = "ลายเซ็น API 2";
        var again = await (await admin.PutAsync("/api/hprp/presets/fragments/api-frag", Json(fragment))).Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal(2, again!["revision"]!["revision"]!.GetValue<int>());

        var deleted = await admin.DeleteAsync("/api/hprp/presets/fragments/api-frag");
        Assert.True((await deleted.Content.ReadFromJsonAsync<JsonObject>())!["archived"]!.GetValue<bool>());
        var listed = await admin.GetFromJsonAsync<JsonArray>("/api/hprp/presets/fragments");
        Assert.DoesNotContain(listed!, f => f!["id"]!.GetValue<string>() == "api-frag");
    }

    [Fact]
    public async Task Export_Import_DryRun_Conflict_KeepBoth_NewTemplateStartsDisabled()
    {
        var admin = Client("dev:alice");
        var export = await admin.GetAsync("/api/hprp/packages/clinical-02-epo-drug/export");
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        Assert.Equal("2", export.Headers.GetValues("X-Hprp-Engine-Version").Single());
        var bytes = await export.Content.ReadAsByteArrayAsync();
        Assert.Contains(Entries(bytes), e => e.StartsWith("library/tables/", StringComparison.Ordinal));

        var plan = await (await Import(admin, bytes, null, dryRun: true)).Content.ReadFromJsonAsync<JsonObject>();
        Assert.All(plan!["items"]!.AsArray(), i => Assert.Equal("same", i!["status"]!.GetValue<string>()));

        // Change the library so the embedded copy conflicts.
        var tableId = plan["items"]!.AsArray().First(i => i!["kind"]!.GetValue<string>() == "tables")!["id"]!.GetValue<string>();
        var detail = await admin.GetFromJsonAsync<JsonObject>($"/api/hprp/library/tables/{tableId}");
        var content = detail!["content"]!.AsObject();
        content["columns"]![0]!["title"] = "CHANGED";
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/hprp/library/tables/{tableId}", new { content })).StatusCode);

        var conflict = await Import(admin, bytes, """{"targetTemplateId":"api-imported"}""");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.True((await conflict.Content.ReadFromJsonAsync<JsonObject>())!["plan"]!["hasConflicts"]!.GetValue<bool>());

        var ok = await Import(admin, bytes, """{"targetTemplateId":"api-imported","defaultResolution":"keep-both"}""");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var result = await ok.Content.ReadFromJsonAsync<JsonObject>();
        Assert.True(result!["createdTemplate"]!.GetValue<bool>());
        Assert.True(result["startsDisabled"]!.GetValue<bool>());
        Assert.Contains(result["library"]!.AsArray(), a => a!["newId"]?.GetValue<string>() == tableId + "-imported");
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/hprp/library/tables/{tableId}-imported")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Import(Client("dev-viewer"), bytes, null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Import(admin, Encoding.UTF8.GetBytes("not a zip"), null)).StatusCode);
    }

    [Fact]
    public async Task SeedExport_Validate_RevisionVersion()
    {
        var admin = Client("dev:alice");
        var package = await admin.GetFromJsonAsync<JsonObject>("/api/hprp/packages/clinical-06-medication");
        var version = package!["manifest"]!["version"]!.GetValue<string>();
        package["labels"]!["th"]!["title"] = "ยา (seed)";
        var put = await admin.PutAsync("/api/hprp/packages/clinical-06-medication", Json(package));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var saved = await put.Content.ReadFromJsonAsync<JsonObject>();
        Assert.NotNull(saved!["version"]);
        Assert.NotEqual(version, saved["version"]!.GetValue<string>());

        var log = await admin.GetFromJsonAsync<JsonObject>("/api/hprp/revisions?templateId=clinical-06-medication");
        Assert.Equal(saved["version"]!.GetValue<string>(), log!["items"]![0]!["version"]!.GetValue<string>());

        var seed = await admin.GetAsync("/api/hprp/packages/clinical-06-medication/seed-export");
        Assert.Equal(HttpStatusCode.OK, seed.StatusCode);
        var files = Entries(await seed.Content.ReadAsByteArrayAsync());
        Assert.Contains("assets/templates/reports/clinical-06-medication/manifest.json", files);
        Assert.Contains("assets/templates/reports/clinical-06-medication/labels.th.json", files);
        Assert.Contains("SEED-README.txt", files);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client("dev-viewer").GetAsync("/api/hprp/packages/clinical-06-medication/seed-export")).StatusCode);

        package["layout"]!["elements"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "ghost",
            ["type"] = "config-table",
            ["presetId"] = "ghost-table-api",
            ["box"] = new JsonObject { ["xMm"] = 0, ["yMm"] = 0, ["wMm"] = 50, ["hMm"] = 20 },
        });
        var invalid = await admin.PostAsync("/api/hprp/validate", Json(package));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("ghost-table-api", await invalid.Content.ReadAsStringAsync());
    }

    private async Task<HttpResponseMessage> Import(HttpClient client, byte[] bytes, string? options, bool dryRun = false)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "upload.hprp");
        if (options is not null)
            form.Add(new StringContent(options, Encoding.UTF8), "options");
        return await client.PostAsync("/api/hprp/packages/import" + (dryRun ? "?dryRun=true" : ""), form);
    }

    private static List<string> Entries(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        return archive.Entries.Select(e => e.FullName).ToList();
    }

    private HttpClient Client(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Tenant-Code", "hosp-a");
        return client;
    }

    private static StringContent Json(JsonNode node) =>
        new(node.ToJsonString(), Encoding.UTF8, "application/json");
}
