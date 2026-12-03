using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hemo.Pdf.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.IdentityModel.Tokens;

namespace Hemo.Pdf.Integration.Tests;

/// <summary>Phase 2 API: Save through the template DB, edit log, revert, reset, and the admin policy.</summary>
public class HprpTemplateDbApiTests : IClassFixture<TemplateDbPdfApiWebApplicationFactory>
{
    private const string Id = "clinical-04-prescription";
    private readonly TemplateDbPdfApiWebApplicationFactory _factory;

    public HprpTemplateDbApiTests(TemplateDbPdfApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Save_Global_Then_Tenant_ResolvesPerTenant_AndIsLogged()
    {
        var admin = Client("dev:alice", "hosp-a");
        var original = await GetPackage(admin, scope: "file");

        var put = await admin.PutAsync($"/api/hprp/packages/{Id}?note=global%20edit", Json(WithLabel(original, "GLOBAL-1")));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var saved = await put.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("global", saved!["scope"]!.GetValue<string>());
        Assert.StartsWith("db:clinical-04-prescription/default/global#r", saved["outputPath"]!.GetValue<string>());

        var putTenant = await admin.PutAsync($"/api/hprp/packages/{Id}?scope=tenant", Json(WithLabel(original, "TENANT-A")));
        Assert.Equal(HttpStatusCode.OK, putTenant.StatusCode);

        var asA = await admin.GetAsync($"/api/hprp/packages/{Id}");
        Assert.Equal("tenant", asA.Headers.GetValues("X-Hprp-Layer").Single());
        Assert.Equal("TENANT-A", Label(await asA.Content.ReadFromJsonAsync<JsonObject>()));

        var asB = Client("dev", "hosp-b");
        Assert.Equal("GLOBAL-1", Label(await GetPackage(asB)));

        // Rendering-side store (api/templates) sees the same resolution.
        var template = await admin.GetFromJsonAsync<JsonObject>($"/api/templates/{Id}");
        Assert.True(template!["hasTenantOverride"]!.GetValue<bool>());
        Assert.StartsWith("db:clinical-04-prescription/default/tenant:hosp-a#r", template["sourcePath"]!.GetValue<string>());

        var log = await admin.GetFromJsonAsync<JsonObject>($"/api/hprp/revisions?templateId={Id}&user=alice&tenant=hosp-a");
        Assert.True(log!["total"]!.GetValue<int>() >= 1);
        var item = log["items"]!.AsArray()[0]!;
        Assert.Equal("alice", item["createdBy"]!.GetValue<string>());
        Assert.Equal("tenant", item["scope"]!.GetValue<string>());
        Assert.Contains("doctorUpdated", item["changeSummary"]!.GetValue<string>());

        // Clean up this test's tenant layer so other tests see a predictable state.
        var reset = await admin.PostAsync($"/api/hprp/packages/{Id}/reset?scope=tenant", null);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Equal("GLOBAL-1", Label(await GetPackage(admin)));
    }

    [Fact]
    public async Task Revert_RestoresEarlierContent_AsNewRevision()
    {
        var admin = Client("dev:bob", "hosp-r");
        var original = await GetPackage(admin, scope: "file");
        const string variantQuery = "?scope=tenant";
        var first = await (await admin.PutAsync($"/api/hprp/packages/{Id}{variantQuery}", Json(WithLabel(original, "R-ONE"))))
            .Content.ReadFromJsonAsync<JsonObject>();
        await admin.PutAsync($"/api/hprp/packages/{Id}{variantQuery}", Json(WithLabel(original, "R-TWO")));
        Assert.Equal("R-TWO", Label(await GetPackage(admin)));

        var firstId = first!["revisionId"]!.GetValue<long>();
        var detail = await admin.GetFromJsonAsync<JsonObject>($"/api/hprp/revisions/{firstId}");
        Assert.Equal("R-ONE", Label(detail!["package"]!.AsObject()));

        var revert = await admin.PostAsync($"/api/hprp/revisions/{firstId}/revert", null);
        Assert.Equal(HttpStatusCode.OK, revert.StatusCode);
        var reverted = await revert.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("revert", reverted!["action"]!.GetValue<string>());
        Assert.Equal(3, reverted["revision"]!.GetValue<int>());
        Assert.Equal("R-ONE", Label(await GetPackage(admin)));

        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync("/api/hprp/revisions/987654321/revert", null)).StatusCode);
    }

    [Fact]
    public async Task NonAdmin_CannotWrite_OrReadEditLog_ButCanRead()
    {
        var admin = Client("dev", "hosp-v");
        var original = await GetPackage(admin, scope: "file");
        var viewer = Client("dev-viewer", "hosp-v");

        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync($"/api/hprp/packages/{Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsync($"/api/hprp/packages/{Id}", Json(original))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/hprp/revisions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync("/api/hprp/revisions/1/revert", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync($"/api/hprp/packages/{Id}/reset", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync("/api/hprp/pack-from-templates", null)).StatusCode);

        var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/hprp/revisions")).StatusCode);
    }

    [Fact]
    public async Task BadScope_And_TenantScopeWithoutTenant_Return400()
    {
        var admin = Client("dev", tenant: null);
        var original = await GetPackage(Client("dev", "x"), scope: "file");
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PutAsync($"/api/hprp/packages/{Id}?scope=tenant", Json(original))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PutAsync($"/api/hprp/packages/{Id}?scope=everyone", Json(original))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/hprp/revisions?scope=everyone")).StatusCode);
    }

    internal static StringContent Json(JsonObject body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    internal static JsonObject WithLabel(JsonObject package, string value)
    {
        var copy = JsonNode.Parse(package.ToJsonString())!.AsObject();
        copy["labels"]!["en"]!["doctorUpdated"] = value;
        return copy;
    }

    internal static string? Label(JsonObject? package) =>
        package?["labels"]?["en"]?["doctorUpdated"]?.GetValue<string>();

    private HttpClient Client(string token, string? tenant)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (tenant is not null)
            client.DefaultRequestHeaders.Add("X-Tenant-Code", tenant);
        return client;
    }

    private static async Task<JsonObject> GetPackage(HttpClient client, string? scope = null)
    {
        var url = $"/api/hprp/packages/{Id}" + (scope is null ? "" : "?scope=" + scope);
        var response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }
}

/// <summary>Real JWT path (Production, no mock): the admin policy reads the Hemopro <c>role</c> claim.</summary>
public class HprpTemplateDbJwtTests : IClassFixture<TemplateDbJwtPdfApiWebApplicationFactory>
{
    private const string Id = "clinical-04-prescription";
    private readonly TemplateDbJwtPdfApiWebApplicationFactory _factory;

    public HprpTemplateDbJwtTests(TemplateDbJwtPdfApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AdminRoleClaim_CanSave_OtherRolesAreForbidden()
    {
        var nurse = Client(CreateToken("hosp-j", "Nurse"));
        var package = await (await nurse.GetAsync($"/api/hprp/packages/{Id}?scope=file")).Content.ReadFromJsonAsync<JsonObject>();
        Assert.NotNull(package);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await nurse.PutAsync($"/api/hprp/packages/{Id}", HprpTemplateDbApiTests.Json(package!))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nurse.GetAsync("/api/hprp/revisions")).StatusCode);

        var admin = Client(CreateToken("hosp-j", "SuperAdministrator"));
        var put = await admin.PutAsync($"/api/hprp/packages/{Id}?scope=tenant",
            HprpTemplateDbApiTests.Json(HprpTemplateDbApiTests.WithLabel(package!, "JWT-ADMIN")));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var log = await admin.GetFromJsonAsync<JsonObject>("/api/hprp/revisions?tenant=hosp-j");
        Assert.Equal("jwt-admin-user", log!["items"]!.AsArray()[0]!["createdBy"]!.GetValue<string>());
    }

    private HttpClient Client(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static string CreateToken(string tenantCode, string role)
    {
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TemplateDbJwtPdfApiWebApplicationFactory.Key)),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: TemplateDbJwtPdfApiWebApplicationFactory.Issuer,
            audience: TemplateDbJwtPdfApiWebApplicationFactory.Issuer,
            claims:
            [
                new Claim(ClaimTypes.NameIdentifier, "u-1"),
                new Claim(ClaimTypes.Name, "jwt-admin-user"),
                new Claim("tenant_code", tenantCode),
                new Claim(ClaimTypes.Role, role),
            ],
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(30),
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

public class TemplateDbPdfApiWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "hprp-api-db-" + Guid.NewGuid().ToString("N"));

    protected string Root(params string[] parts) =>
        Path.GetFullPath(Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", "..", .. parts]));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_temp);
        builder.UseSetting("HemoPdf:UseMockServices", "true");
        builder.UseSetting("HemoPdf:UseServerFetch", "false");
        builder.UseSetting("HemoPdf:BrandingRootPath", Root("assets", "branding"));
        builder.UseSetting("HemoPdf:TemplatesRootPath", Root("assets", "templates"));
        builder.UseSetting("HemoPdf:PackagesRootPath", Path.Combine(_temp, "packages"));
        builder.UseSetting("HemoPdf:PackagesWritePath", Path.Combine(_temp, "packages"));
        builder.UseSetting("HemoPdf:EnableHprpStudioWrite", "true");
        builder.UseSetting("HemoPdf:CorsOrigins:0", "http://localhost:4200");
        builder.UseSetting("HemoPdf:TemplateDb:Provider", "Sqlite");
        builder.UseSetting("HemoPdf:TemplateDb:ConnectionString", $"Data Source={Path.Combine(_temp, "templates.db")};Pooling=False");
        Configure(builder);
    }

    protected virtual void Configure(IWebHostBuilder builder)
    {
    }
}

public sealed class TemplateDbJwtPdfApiWebApplicationFactory : TemplateDbPdfApiWebApplicationFactory
{
    public const string Issuer = "http://localhost/";
    public const string Key = "NAmO0mtmIV4ZWSZ92vRlwj810XzFXsnH";

    protected override void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("HemoPdf:UseMockServices", "false");
        builder.UseSetting("HemoPdf:Jwt:Issuer", Issuer);
        builder.UseSetting("HemoPdf:Jwt:Key", Key);
        builder.UseSetting("HemoPdf:StudioAdminRoles:0", "SuperAdministrator");
        builder.UseSetting(WebHostDefaults.EnvironmentKey, "Production");
    }
}
