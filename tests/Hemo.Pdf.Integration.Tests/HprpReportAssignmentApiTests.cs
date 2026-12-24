using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using UglyToad.PdfPig;

namespace Hemo.Pdf.Integration.Tests;

/// <summary>
/// HEM-1074 end to end through the API: Studio "save as new template" (copy of default-designer without the fluid
/// section), assign it to a tenant, print without any HemoAdmin setting, draft vs publish, then clear the assignment.
/// </summary>
public class HprpReportAssignmentApiTests : IClassFixture<TemplateDbPdfApiWebApplicationFactory>
{
    private const string Id = "clinical-03-hemodialysis-record";
    private const string Tenant = "hosp-assign";
    private const string Other = "hosp-assign-other";
    private const string Key = "assignclinic";
    private readonly TemplateDbPdfApiWebApplicationFactory _factory;

    public HprpReportAssignmentApiTests(TemplateDbPdfApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SaveAsNew_Assign_Print_DraftPublish_Clear()
    {
        var client = Client();
        var source = (await client.GetFromJsonAsync<JsonObject>($"/api/hprp/packages/{Id}?variant=default-designer&scope=file"))!;
        var withoutFluid = JsonNode.Parse(source.ToJsonString())!.AsObject();
        var elements = withoutFluid["layout"]!["elements"]!.AsArray();
        // HEM-1074 (G): the element fluid summary is one row per mode (hd-fluid-hd / hd-fluid-hdf); drop both.
        var fluidRows = elements.Where(e => e!["id"]!.GetValue<string>().StartsWith("hd-fluid", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, fluidRows.Count);
        foreach (var f in fluidRows)
            elements.Remove(f);

        var created = await client.PostAsJsonAsync($"/api/hprp/templates/{Id}/save-as-new", new
        {
            key = Key,
            displayName = "Assign Clinic",
            package = withoutFluid,
            assignToTenant = Tenant,
        });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var result = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(Key, result["variant"]!.GetValue<string>());
        Assert.NotNull(result["assignment"]);

        var again = await client.PostAsJsonAsync($"/api/hprp/templates/{Id}/save-as-new", new { key = Key });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var templates = (await client.GetFromJsonAsync<JsonArray>($"/api/hprp/report-assignments/{Id}/templates"))!;
        Assert.Contains(templates, t => t!["variant"]!.GetValue<string>() == Key);

        var effective = (await client.GetFromJsonAsync<JsonObject>($"/api/hprp/report-assignments/{Tenant}/{Id}?layoutProfile=Default"))!;
        Assert.Equal("binding", effective["source"]!.GetValue<string>());
        Assert.Equal(Key, effective["variant"]!.GetValue<string>());

        // Assigned tenant prints the new template (no fluid section) with no pdfLayoutVariant; others keep the baseline.
        Assert.DoesNotContain("50% Glucose", Text(await Print(client, Tenant)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("50% Glucose", Text(await Print(Client(Other), Other)), StringComparison.OrdinalIgnoreCase);

        // Draft with the fluid section back: not printed until published.
        var restored = JsonNode.Parse(source.ToJsonString())!.AsObject();
        var current = (await client.GetFromJsonAsync<JsonObject>($"/api/hprp/packages/{Id}?variant={Key}&scope=global"))!;
        restored["manifest"] = current["manifest"]!.DeepClone();
        var draft = await client.PutAsync($"/api/hprp/packages/{Id}?variant={Key}&scope=global&mode=draft",
            new StringContent(restored.ToJsonString(), Encoding.UTF8, "application/json"));
        Assert.True(draft.IsSuccessStatusCode, await draft.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/hprp/packages/{Id}/draft?variant={Key}&scope=global")).StatusCode);
        Assert.DoesNotContain("50% Glucose", Text(await Print(client, Tenant)), StringComparison.OrdinalIgnoreCase);

        var publish = await client.PostAsync($"/api/hprp/packages/{Id}/publish?variant={Key}&scope=global", null);
        Assert.True(publish.IsSuccessStatusCode, await publish.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/hprp/packages/{Id}/draft?variant={Key}&scope=global")).StatusCode);
        Assert.Contains("50% Glucose", Text(await Print(client, Tenant)), StringComparison.OrdinalIgnoreCase);

        // Clearing the assignment falls back to pdfLayoutVariant / baseline.
        var clear = await client.DeleteAsync($"/api/hprp/report-assignments/{Tenant}/{Id}");
        Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
        var after = (await client.GetFromJsonAsync<JsonObject>($"/api/hprp/report-assignments/{Tenant}/{Id}?layoutProfile=Default"))!;
        Assert.Equal("baseline", after["source"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/hprp/report-assignments/{Tenant}/{Id}")).StatusCode);
    }

    [Fact]
    public async Task Assign_BaselineOrUnknownTemplate_IsRejected()
    {
        var client = Client();
        var bad = await client.PutAsJsonAsync($"/api/hprp/report-assignments/{Tenant}/{Id}", new { variant = "thaiur" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var unknown = await client.PutAsJsonAsync($"/api/hprp/report-assignments/{Tenant}/{Id}", new { variant = "no-such-template" });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task DraftPut_ReportsDialysisColumnIssues_PublishRejectsThem()
    {
        var client = Client();
        const string tenant = "hosp-assign-draft";
        var package = (await client.GetFromJsonAsync<JsonObject>($"/api/hprp/packages/{Id}?variant=thaiur-designer&scope=file"))!;
        var table = package["layout"]!["elements"]!.AsArray()
            .Single(e => e!["id"]!.GetValue<string>() == "el-dialysis-hd")!.AsObject();
        var columns = (table["tablePreset"]?["columns"] ?? table["columns"])!.AsArray();
        columns.RemoveAt(columns.Count - 1);

        var draft = await client.PutAsync($"/api/hprp/packages/{Id}?variant=thaiur-designer&scope=tenant&tenant={tenant}&mode=draft",
            new StringContent(package.ToJsonString(), Encoding.UTF8, "application/json"));
        Assert.True(draft.IsSuccessStatusCode, await draft.Content.ReadAsStringAsync());
        var body = (await draft.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Contains(body["issues"]!.AsArray(), i => i!["code"]!.GetValue<string>() == "binding-missing-column");

        var publish = await client.PostAsync($"/api/hprp/packages/{Id}/publish?variant=thaiur-designer&scope=tenant&tenant={tenant}", null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, publish.StatusCode);
        var discard = await client.DeleteAsync($"/api/hprp/packages/{Id}/draft?variant=thaiur-designer&scope=tenant&tenant={tenant}");
        Assert.Equal(HttpStatusCode.OK, discard.StatusCode);
    }

    private static async Task<byte[]> Print(HttpClient client, string tenant)
    {
        var data = JsonNode.Parse(File.ReadAllText(MockPath()))!.AsObject();
        data["layoutContext"]!["layoutProfile"] = "Default";
        var response = await client.PostAsJsonAsync("/api/pdf/generate", new
        {
            reportTemplateId = Id,
            tenantCode = tenant,
            entityId = data["id"]!.GetValue<string>(),
            data,
            signatures = new { isFullySigned = true, signatures = new[] { new { signerName = "Nurse" } } },
        });
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{tenant}: {response.StatusCode} {Encoding.UTF8.GetString(bytes)[..Math.Min(300, bytes.Length)]}");
        return bytes;
    }

    private static string Text(byte[] pdf)
    {
        using var doc = PdfDocument.Open(new MemoryStream(pdf));
        return string.Concat(doc.GetPages().Select(p => p.Text));
    }

    private HttpClient Client(string tenant = Tenant)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "dev:assigner");
        client.DefaultRequestHeaders.Add("X-Tenant-Code", tenant);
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
