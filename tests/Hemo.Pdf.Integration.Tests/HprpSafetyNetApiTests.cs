using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Hemo.Pdf.Integration.Tests;

/// <summary>Phase 4.5 "Safety net": save-guard, print problem details, tenant export, import limits.</summary>
public class HprpSafetyNetApiTests : IClassFixture<TemplateDbPdfApiWebApplicationFactory>
{
    private const string C01 = "clinical-01-hct-epo";
    private readonly TemplateDbPdfApiWebApplicationFactory _factory;

    public HprpSafetyNetApiTests(TemplateDbPdfApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private HttpClient Client(string token = "dev:goody", string tenant = "hosp-safe")
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Tenant-Code", tenant);
        return client;
    }

    private static async Task<JsonObject> Read(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    /// <summary>clinical-01 with the "annual" table switched to an inline preset whose columns are edited.</summary>
    private static async Task<JsonObject> Clinical01WithColumns(HttpClient client, Action<JsonArray> editColumns, Action<JsonObject>? editElement = null)
    {
        var package = await Read(client, $"/api/hprp/packages/{C01}?scope=file");
        var preset = await Read(client, "/api/hprp/presets/tables/hct-epo-annual-v1");
        editColumns(preset["columns"]!.AsArray());
        var annual = package["layout"]!["elements"]!.AsArray().First(e => e!["id"]!.GetValue<string>() == "annual")!.AsObject();
        annual["tablePreset"] = preset;
        editElement?.Invoke(annual);
        return package;
    }

    [Fact]
    public async Task Save_DuplicateColumnKey_Returns422_NamingElementAndColumn_AndIsNotStored()
    {
        var admin = Client();
        var package = await Clinical01WithColumns(admin, cols => cols.Add(new JsonObject { ["id"] = "hb", ["title"] = "Hb ซ้ำ", ["weight"] = 1 }));

        var put = await admin.PutAsync($"/api/hprp/packages/{C01}?scope=tenant&tenant=hosp-safe", HprpTemplateDbApiTests.Json(package));
        Assert.Equal((HttpStatusCode)422, put.StatusCode);
        Assert.Equal("application/problem+json", put.Content.Headers.ContentType!.MediaType);
        var problem = (await put.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("layout-invalid", problem["code"]!.GetValue<string>());
        var error = problem["errors"]!.AsArray()[0]!;
        Assert.Equal("duplicate-column", error["code"]!.GetValue<string>());
        Assert.Equal("annual", error["elementId"]!.GetValue<string>());
        Assert.Equal("hb", error["column"]!.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace(error["messageTh"]!.GetValue<string>()));

        var revisions = await Read(admin, $"/api/hprp/revisions?templateId={C01}&tenant=hosp-safe");
        Assert.Equal(0, revisions["total"]!.GetValue<int>());

        var validate = await admin.PostAsync("/api/hprp/validate", HprpTemplateDbApiTests.Json(package));
        Assert.Equal((HttpStatusCode)422, validate.StatusCode);
    }

    [Fact]
    public async Task Save_BindingToMissingColumn_Returns422()
    {
        var admin = Client();
        var package = await Clinical01WithColumns(admin, _ => { }, annual =>
            annual["bindings"]!.AsArray().Add(new JsonObject { ["path"] = "months[].entries[].nurse", ["column"] = "nurse", ["context"] = "entry" }));
        var put = await admin.PutAsync($"/api/hprp/packages/{C01}?scope=tenant&tenant=hosp-safe-b", HprpTemplateDbApiTests.Json(package));
        Assert.Equal((HttpStatusCode)422, put.StatusCode);
        var problem = (await put.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("binding-missing-column", problem["errors"]!.AsArray()[0]!["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task Export_WithTenant_ContainsTheOverride_AndNamesTheTenant()
    {
        const string id = "clinical-04-prescription";
        var admin = Client(tenant: "hosp-exp");
        var file = await Read(admin, $"/api/hprp/packages/{id}?scope=file");
        var put = await admin.PutAsync($"/api/hprp/packages/{id}?scope=tenant&tenant=hosp-exp",
            HprpTemplateDbApiTests.Json(HprpTemplateDbApiTests.WithLabel(file, "TENANT-EXPORT-42")));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var tenantExport = await admin.GetAsync($"/api/hprp/packages/{id}/export?tenant=hosp-exp");
        Assert.Equal(HttpStatusCode.OK, tenantExport.StatusCode);
        Assert.Equal("tenant", tenantExport.Headers.GetValues("X-Hprp-Layer").Single());
        Assert.Equal("hosp-exp", tenantExport.Headers.GetValues("X-Hprp-Tenant").Single());
        Assert.Contains("__tenant-hosp-exp", tenantExport.Content.Headers.ContentDisposition!.FileNameStar ?? tenantExport.Content.Headers.ContentDisposition.FileName);
        Assert.Contains("TENANT-EXPORT-42", ZipText(await tenantExport.Content.ReadAsByteArrayAsync()));

        // No tenant: the global layer / file seed, without the override and without a tenant in the name.
        var globalExport = await admin.GetAsync($"/api/hprp/packages/{id}/export");
        Assert.DoesNotContain("__tenant-", globalExport.Content.Headers.ContentDisposition!.FileNameStar ?? globalExport.Content.Headers.ContentDisposition.FileName);
        Assert.DoesNotContain("TENANT-EXPORT-42", ZipText(await globalExport.Content.ReadAsByteArrayAsync()));

        // A tenant without an override falls back and says so through the layer header.
        var none = await admin.GetAsync($"/api/hprp/packages/{id}/export?tenant=hosp-none");
        Assert.NotEqual("tenant", none.Headers.GetValues("X-Hprp-Layer").Single());
        Assert.Equal("", none.Headers.GetValues("X-Hprp-Tenant").Single());
    }

    [Fact]
    public async Task EditorDraftExport_UsesServerPacker_EmbedsLibraryAndSample_AndIsNotSaved()
    {
        var admin = Client(tenant: "hosp-draft");
        var file = await Read(admin, $"/api/hprp/packages/{C01}?scope=file");
        var draft = JsonNode.Parse(file.ToJsonString())!.AsObject();
        var labels = draft["labels"] as JsonObject ?? new JsonObject();
        draft["labels"] = labels;
        if (labels["en"] is not JsonObject en)
            labels["en"] = en = new JsonObject();
        en["zzSafetyNetMarker"] = "UNSAVED-DRAFT-7";

        var stored = await admin.GetAsync($"/api/hprp/packages/{C01}/export");
        var response = await admin.PostAsync($"/api/hprp/packages/{C01}/export", HprpTemplateDbApiTests.Json(draft));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("draft", response.Headers.GetValues("X-Hprp-Layer").Single());
        var embedded = response.Headers.GetValues("X-Hprp-Embedded").Single();
        Assert.False(string.IsNullOrEmpty(embedded));
        Assert.Equal(stored.Headers.GetValues("X-Hprp-Embedded").Single(), embedded);

        var bytes = await response.Content.ReadAsByteArrayAsync();
        using (var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
        {
            Assert.Contains(zip.Entries, e => e.FullName.StartsWith("library/", StringComparison.Ordinal));
            Assert.Contains(zip.Entries, e => e.FullName == "sample.json");
        }
        Assert.Contains("UNSAVED-DRAFT-7", ZipText(bytes));

        var revisions = await Read(admin, $"/api/hprp/revisions?templateId={C01}&tenant=hosp-draft");
        Assert.Equal(0, revisions["total"]!.GetValue<int>());

        var mismatch = await admin.PostAsync("/api/hprp/packages/clinical-02-epo-drug/export", HprpTemplateDbApiTests.Json(draft));
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
    }

    [Fact]
    public async Task SaveNote_IsStoredOnTheRevision_AndEditorShipsTheUnsavedGuard()
    {
        const string id = "clinical-04-prescription";
        var admin = Client(tenant: "hosp-note");
        var file = await Read(admin, $"/api/hprp/packages/{id}?scope=file");
        var note = "แก้หัวตาราง ทดสอบ S3";
        var put = await admin.PutAsync($"/api/hprp/packages/{id}?scope=tenant&tenant=hosp-note&note={Uri.EscapeDataString(note)}",
            HprpTemplateDbApiTests.Json(HprpTemplateDbApiTests.WithLabel(file, "NOTE")));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var log = await Read(admin, $"/api/hprp/revisions?templateId={id}&tenant=hosp-note");
        Assert.Equal(note, log["items"]!.AsArray()[0]!["note"]!.GetValue<string>());

        var html = await admin.GetStringAsync("/hprp-studio/editor.html");
        Assert.Contains("id=\"saveNote\"", html);
        Assert.Contains("dirty-badge", html);
        var js = await admin.GetStringAsync("/hprp-studio/studio.js");
        Assert.Contains("beforeunload", js);
        Assert.Contains("confirmDiscard(", js);
        Assert.Contains("\"note=\"", js);
    }

    [Fact]
    public async Task Import_ZipBomb_IsRejectedWithAClearMessage()
    {
        var admin = Client();
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Entry(string name, byte[] bytes)
            {
                using var s = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                s.Write(bytes);
            }

            Entry("manifest.json", """{"id":"bomb-demo","engineVersion":1}"""u8.ToArray());
            Entry("layout.json", """{"elements":[]}"""u8.ToArray());
            Entry("sample.json", new byte[6 * 1024 * 1024]);
        }

        Assert.True(ms.Length < 100_000, "the upload itself is small: " + ms.Length);
        var form = new MultipartFormDataContent { { new ByteArrayContent(ms.ToArray()), "file", "bomb.hprp" } };
        var response = await admin.PostAsync("/api/hprp/packages/import?dryRun=true", form);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains("นำเข้าไม่ได้", text);
        Assert.Contains("sample.json", text);
    }

    private static string ZipText(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        return string.Concat(zip.Entries.Select(e =>
        {
            using var reader = new StreamReader(e.Open());
            return reader.ReadToEnd();
        }));
    }

    [Fact]
    public async Task Save_ValidNewBlankColumn_IsDryRenderedAndStored()
    {
        var admin = Client();
        var package = await Clinical01WithColumns(admin, cols => cols.Add(new JsonObject { ["id"] = "signature", ["title"] = "ลายเซ็นผู้ฉีด", ["weight"] = 1 }));
        var put = await admin.PutAsync($"/api/hprp/packages/{C01}?scope=tenant&tenant=hosp-safe-c", HprpTemplateDbApiTests.Json(package));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
    }
}
