using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;

namespace Hemo.Pdf.Integration.Tests;

/// <summary>
/// HEM-1074 Phase 1/2 API: clinical-03 schema comes from the live-schema bridge (local model fallback here, no
/// Web.Api), /validate reports unknown binds, publish?strictBinds=true refuses them with 422 bind-unknown.
/// </summary>
public class HprpLiveSchemaApiTests : IClassFixture<TemplateDbPdfApiWebApplicationFactory>
{
    private const string Id = "clinical-03-hemodialysis-record";
    private const string Tenant = "hosp-live-schema";
    private readonly TemplateDbPdfApiWebApplicationFactory _factory;

    public HprpLiveSchemaApiTests(TemplateDbPdfApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private HttpClient Client()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "dev:goody");
        client.DefaultRequestHeaders.Add("X-Tenant-Code", Tenant);
        return client;
    }

    private static StringContent Json(JsonObject body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    private static IEnumerable<JsonObject> Flatten(JsonArray fields)
    {
        foreach (var f in fields.OfType<JsonObject>())
        {
            yield return f;
            if (f["children"] is JsonArray kids)
            {
                foreach (var c in Flatten(kids))
                    yield return c;
            }
        }
    }

    private static JsonObject? FirstWithBind(JsonNode? node)
    {
        if (node is JsonObject o)
        {
            if (o["bind"] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
                return o;
            foreach (var (_, child) in o)
            {
                if (FirstWithBind(child) is { } hit)
                    return hit;
            }
        }
        else if (node is JsonArray a)
        {
            foreach (var child in a)
            {
                if (FirstWithBind(child) is { } hit)
                    return hit;
            }
        }

        return null;
    }

    [Fact]
    public async Task Clinical03Schema_IsAuthoritative_WithBackendAndComputedFields()
    {
        var client = Client();
        foreach (var url in new[] { $"/api/hprp/packages/{Id}/schema?variant=default-designer", "/api/hprp/adapters/hemosheet-record/schema" })
        {
            var response = await client.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.OK, url + " " + response.StatusCode);
            var schema = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.True(schema["authoritative"]!.GetValue<bool>(), url);
            Assert.Equal("local-model-fallback", schema["source"]!.GetValue<string>());
            var fields = Flatten(schema["fields"]!.AsArray()).ToList();
            Assert.Contains(fields, f => (string?)f["path"] == "patient.name" && (string?)f["origin"] == "backend");
            Assert.Contains(fields, f => (string?)f["path"] == "defaultForm.fluid.boxSub" && (string?)f["origin"] == "computed");
        }
    }

    [Fact]
    public async Task UnknownBind_IsAWarningOnValidate_And422OnStrictPublish_ButPublishesWithoutStrict()
    {
        var client = Client();
        var package = (await client.GetFromJsonAsync<JsonObject>($"/api/hprp/packages/{Id}?variant=default-designer&scope=file"))!;

        var clean = await client.PostAsync("/api/hprp/validate", Json(package));
        Assert.True(clean.IsSuccessStatusCode, await clean.Content.ReadAsStringAsync());
        var cleanBody = (await clean.Content.ReadFromJsonAsync<JsonObject>())!;
        var cleanUnknown = cleanBody["schemaBinds"]!["unknown"]!.AsArray();
        Assert.True(cleanUnknown.Count == 0, cleanUnknown.ToJsonString());
        Assert.True(cleanBody["schemaBinds"]!["checked"]!.GetValue<int>() > 20);

        var target = FirstWithBind(package["layout"]);
        Assert.NotNull(target);
        target!["bind"] = "patient.nicknameQa";

        var validate = await client.PostAsync("/api/hprp/validate", Json(package));
        Assert.True(validate.IsSuccessStatusCode, await validate.Content.ReadAsStringAsync());
        var unknown = (await validate.Content.ReadFromJsonAsync<JsonObject>())!["schemaBinds"]!["unknown"]!.AsArray();
        Assert.Equal("patient.nicknameQa", Assert.Single(unknown)!["bind"]!.GetValue<string>());

        var draft = await client.PutAsync($"/api/hprp/packages/{Id}?variant=default-designer&scope=tenant&tenant={Tenant}&mode=draft", Json(package));
        Assert.True(draft.IsSuccessStatusCode, await draft.Content.ReadAsStringAsync());

        var strict = await client.PostAsync($"/api/hprp/packages/{Id}/publish?variant=default-designer&scope=tenant&tenant={Tenant}&strictBinds=true", null);
        Assert.Equal((HttpStatusCode)422, strict.StatusCode);
        var problem = (await strict.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("bind-unknown", problem["code"]!.GetValue<string>());
        var error = Assert.Single(problem["errors"]!.AsArray())!;
        Assert.Equal("patient.nicknameQa", error["bind"]!.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace(error["messageTh"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/hprp/packages/{Id}/draft?variant=default-designer&scope=tenant&tenant={Tenant}")).StatusCode);

        var publish = await client.PostAsync($"/api/hprp/packages/{Id}/publish?variant=default-designer&scope=tenant&tenant={Tenant}", null);
        Assert.True(publish.IsSuccessStatusCode, await publish.Content.ReadAsStringAsync());
    }
}
