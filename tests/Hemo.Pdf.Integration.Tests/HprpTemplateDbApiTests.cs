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

/// <summary>
/// Real JWT path (Production, no mock), Phase 2b: the system admin is a HemoAdmin platform admin
/// (second JwtBearer scheme). Hemopro tokens — any role — may read but never write.
/// </summary>
public class HprpTemplateDbJwtTests : IClassFixture<TemplateDbJwtPdfApiWebApplicationFactory>
{
    private const string Id = "clinical-04-prescription";
    private readonly TemplateDbJwtPdfApiWebApplicationFactory _factory;

    public HprpTemplateDbJwtTests(TemplateDbJwtPdfApiWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HemoAdminPlatformAdmin_CanWrite_AndUserNameIsLogged()
    {
        var admin = Client(TestTokens.HemoAdmin("platform.alice", "PlatformAdmin"), tenant: "hosp-j");
        var package = await GetPackage(admin);

        var put = await admin.PutAsync($"/api/hprp/packages/{Id}?scope=tenant",
            HprpTemplateDbApiTests.Json(HprpTemplateDbApiTests.WithLabel(package, "HEMOADMIN-WRITE")));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var resolved = await admin.GetAsync($"/api/hprp/packages/{Id}");
        Assert.Equal("tenant", resolved.Headers.GetValues("X-Hprp-Layer").Single());
        Assert.Equal("HEMOADMIN-WRITE", HprpTemplateDbApiTests.Label(await resolved.Content.ReadFromJsonAsync<JsonObject>()));

        var log = await admin.GetFromJsonAsync<JsonObject>("/api/hprp/revisions?tenant=hosp-j");
        Assert.Equal("platform.alice", log!["items"]!.AsArray()[0]!["createdBy"]!.GetValue<string>());

        // SuperPlatformAdmin (bootstrap root) is also a system admin, as in HemoAdmin's own platform policy.
        var root = Client(TestTokens.HemoAdmin("root", "SuperPlatformAdmin"), tenant: null);
        var global = await root.PutAsync($"/api/hprp/packages/{Id}",
            HprpTemplateDbApiTests.Json(HprpTemplateDbApiTests.WithLabel(package, "ROOT-GLOBAL")));
        Assert.Equal(HttpStatusCode.OK, global.StatusCode);
        var reset = await root.PostAsync($"/api/hprp/packages/{Id}/reset", null);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
    }

    [Theory]
    [InlineData("Nurse")]
    [InlineData("SuperAdministrator")]
    [InlineData("PlatformAdmin")] // a Hemopro token claiming the HemoAdmin role is still not system admin
    public async Task HemoProToken_CanRead_ButWriteIs403(string role)
    {
        var user = Client(TestTokens.HemoPro("hosp-j", role), tenant: null);
        var read = await user.GetAsync($"/api/hprp/packages/{Id}?scope=file");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var package = (await read.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(HttpStatusCode.OK, (await user.GetAsync($"/api/templates/{Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await user.PutAsync($"/api/hprp/packages/{Id}", HprpTemplateDbApiTests.Json(package))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/hprp/revisions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsync($"/api/hprp/packages/{Id}/reset", null)).StatusCode);
    }

    [Fact]
    public async Task HemoAdminNonPlatformRole_CanRead_ButWriteIs403()
    {
        var support = Client(TestTokens.HemoAdmin("support.bob", "SupportStaff"), tenant: "hosp-j");
        var package = await GetPackage(support);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await support.PutAsync($"/api/hprp/packages/{Id}", HprpTemplateDbApiTests.Json(package))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/hprp/revisions")).StatusCode);
    }

    [Fact]
    public async Task NoToken_Or_BadSignature_Is401()
    {
        var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/hprp/packages/{Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PutAsync($"/api/hprp/packages/{Id}", new StringContent("{}", Encoding.UTF8, "application/json"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/hprp/revisions")).StatusCode);

        var forged = Client(TestTokens.HemoAdmin("mallory", "PlatformAdmin", key: "not-the-hemo-admin-key-0123456789"), tenant: null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await forged.GetAsync("/api/hprp/revisions")).StatusCode);

        var expired = Client(TestTokens.HemoAdmin("late", "PlatformAdmin", expiresInMinutes: -5), tenant: null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await expired.GetAsync("/api/hprp/revisions")).StatusCode);
    }

    [Fact]
    public async Task HemoAdminToken_IsNotAccepted_OutsideStudioEndpoints()
    {
        var admin = Client(TestTokens.HemoAdmin("platform.alice", "PlatformAdmin"), tenant: "hosp-j");
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("/api/branding")).StatusCode);
    }

    internal static async Task<JsonObject> GetPackage(HttpClient client)
    {
        var response = await client.GetAsync($"/api/hprp/packages/{Id}?scope=file");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private HttpClient Client(string token, string? tenant)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (tenant is not null)
            client.DefaultRequestHeaders.Add("X-Tenant-Code", tenant);
        return client;
    }
}

/// <summary>HemoAdmin scheme not configured (production default): nobody can write, HemoAdmin tokens are rejected.</summary>
public class HprpTemplateDbHemoAdminDisabledTests : IClassFixture<TemplateDbHemoAdminDisabledWebApplicationFactory>
{
    private const string Id = "clinical-04-prescription";
    private readonly TemplateDbHemoAdminDisabledWebApplicationFactory _factory;

    public HprpTemplateDbHemoAdminDisabledTests(TemplateDbHemoAdminDisabledWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task DisabledScheme_DeniesEveryone()
    {
        var hemoAdmin = _factory.CreateClient();
        hemoAdmin.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TestTokens.HemoAdmin("platform.alice", "PlatformAdmin"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await hemoAdmin.GetAsync("/api/hprp/revisions")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await hemoAdmin.GetAsync($"/api/hprp/packages/{Id}")).StatusCode);

        var hemoPro = _factory.CreateClient();
        hemoPro.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TestTokens.HemoPro("hosp-j", "SuperAdministrator"));
        var read = await hemoPro.GetAsync($"/api/hprp/packages/{Id}?scope=file");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var package = (await read.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(HttpStatusCode.Forbidden,
            (await hemoPro.PutAsync($"/api/hprp/packages/{Id}", HprpTemplateDbApiTests.Json(package))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await hemoPro.GetAsync("/api/hprp/revisions")).StatusCode);
    }
}

/// <summary>Tokens shaped exactly like the issuers': Hemopro AuthService and HemoAdmin AdminTokenService.</summary>
internal static class TestTokens
{
    public static string HemoPro(string tenantCode, string role) => Write(
        TemplateDbJwtPdfApiWebApplicationFactory.Issuer,
        TemplateDbJwtPdfApiWebApplicationFactory.Key,
        [
            new Claim(ClaimTypes.NameIdentifier, "u-1"),
            new Claim(ClaimTypes.Name, "jwt-hemopro-user"),
            new Claim("tenant_code", tenantCode),
            new Claim(ClaimTypes.Role, role),
        ],
        30);

    /// <summary>Same construction as HemoAdmin.Api AdminTokenService.IssueAccessTokenAsync (iss = aud, HS256).</summary>
    public static string HemoAdmin(string username, string staffRole, string? key = null, int expiresInMinutes = 15) => Write(
        TemplateDbJwtPdfApiWebApplicationFactory.HemoAdminIssuer,
        key ?? TemplateDbJwtPdfApiWebApplicationFactory.HemoAdminKey,
        [
            new Claim(ClaimTypes.Name, username),
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.Role, staffRole),
            new Claim("Permission", "admin-global"),
        ],
        expiresInMinutes);

    private static string Write(string issuer, string key, Claim[] claims, int expiresInMinutes)
    {
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256);
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: issuer,
            claims: claims,
            notBefore: expiresInMinutes < 0 ? now.AddMinutes(expiresInMinutes - 10) : now.AddMinutes(-1),
            expires: now.AddMinutes(expiresInMinutes),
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
    public const string HemoAdminIssuer = "hemo-admin-test";
    public const string HemoAdminKey = "hemo-admin-test-signing-key-0123456789";

    protected override void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("HemoPdf:UseMockServices", "false");
        builder.UseSetting("HemoPdf:Jwt:Issuer", Issuer);
        builder.UseSetting("HemoPdf:Jwt:Key", Key);
        builder.UseSetting("HemoPdf:HemoAdminJwt:Issuer", HemoAdminIssuer);
        builder.UseSetting("HemoPdf:HemoAdminJwt:Key", HemoAdminKey);
        builder.UseSetting(WebHostDefaults.EnvironmentKey, "Production");
    }
}

public sealed class TemplateDbHemoAdminDisabledWebApplicationFactory : TemplateDbPdfApiWebApplicationFactory
{
    protected override void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("HemoPdf:UseMockServices", "false");
        builder.UseSetting("HemoPdf:Jwt:Issuer", TemplateDbJwtPdfApiWebApplicationFactory.Issuer);
        builder.UseSetting("HemoPdf:Jwt:Key", TemplateDbJwtPdfApiWebApplicationFactory.Key);
        builder.UseSetting(WebHostDefaults.EnvironmentKey, "Production");
    }
}
