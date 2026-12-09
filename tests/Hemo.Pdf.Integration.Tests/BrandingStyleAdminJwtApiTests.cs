using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;

namespace Hemo.Pdf.Integration.Tests;

/// <summary>
/// HEM-1074: the legacy <c>PUT api/branding/style</c> takes the same Studio-admin policy as
/// <c>PUT api/hprp/branding/style</c> (real JWTs: HemoPro vs HemoAdmin). Branding files are a temp copy.
/// </summary>
public class BrandingStyleAdminJwtApiTests : IClassFixture<BrandingStyleAdminJwtApiTests.JwtBrandingFactory>
{
    private readonly JwtBrandingFactory _factory;

    public BrandingStyleAdminJwtApiTests(JwtBrandingFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LegacyPutStyle_HemoProUser_Is403_EvenWithAdminRoleClaim()
    {
        foreach (var role in new[] { "Nurse", "SuperAdministrator", "PlatformAdmin" })
        {
            var response = await Client(TestTokens.HemoPro("tenant-demo-a", role))
                .PutAsJsonAsync("/api/branding/style", new { sectionHeaderBackground = "#111111" });
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("PlatformAdmin")]
    [InlineData("SuperPlatformAdmin")]
    public async Task LegacyPutStyle_HemoAdminPlatformAdmin_Is200(string staffRole)
    {
        var response = await Client(TestTokens.HemoAdmin("platform.alice", staffRole))
            .PutAsJsonAsync("/api/branding/style", new { sectionHeaderBackground = "#222222" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task LegacyPutStyle_HemoAdminNonPlatformRole_Is403()
    {
        var response = await Client(TestTokens.HemoAdmin("support.bob", "SupportStaff"))
            .PutAsJsonAsync("/api/branding/style", new { sectionHeaderBackground = "#333333" });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task LegacyGet_HemoProUser_StillReads()
    {
        var response = await Client(TestTokens.HemoPro("tenant-demo-a", "Nurse")).GetAsync("/api/branding");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private HttpClient Client(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Tenant-Code", "tenant-demo-a");
        return client;
    }

    public sealed class JwtBrandingFactory : TemplateDbPdfApiWebApplicationFactory
    {
        public string BrandingRoot { get; } = Path.Combine(Path.GetTempPath(), "hprp-branding-jwt-" + Guid.NewGuid().ToString("N"));

        protected override void Configure(IWebHostBuilder builder)
        {
            Directory.CreateDirectory(BrandingRoot);
            foreach (var name in new[] { "default.json", "tenant-demo-a.json", "tenant-demo-b.json" })
                File.Copy(Root("assets", "branding", name), Path.Combine(BrandingRoot, name), overwrite: true);
            builder.UseSetting("HemoPdf:BrandingRootPath", BrandingRoot);
            builder.UseSetting("HemoPdf:UseMockServices", "false");
            builder.UseSetting("HemoPdf:Jwt:Issuer", TemplateDbJwtPdfApiWebApplicationFactory.Issuer);
            builder.UseSetting("HemoPdf:Jwt:Key", TemplateDbJwtPdfApiWebApplicationFactory.Key);
            builder.UseSetting("HemoPdf:HemoAdminJwt:Issuer", TemplateDbJwtPdfApiWebApplicationFactory.HemoAdminIssuer);
            builder.UseSetting("HemoPdf:HemoAdminJwt:Key", TemplateDbJwtPdfApiWebApplicationFactory.HemoAdminKey);
            builder.UseSetting(WebHostDefaults.EnvironmentKey, "Production");
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            try { Directory.Delete(BrandingRoot, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}