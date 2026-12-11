using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;

namespace Hemo.Pdf.Integration.Tests;

/// <summary>HEM-1074 Phase 8: tenant section-header color edited from Report Studio (<c>api/hprp/branding</c>).</summary>
public class HprpStudioBrandingApiTests : IClassFixture<HprpStudioBrandingApiTests.Factory>
{
    private readonly Factory _factory;

    public HprpStudioBrandingApiTests(Factory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Get_FallsBackToDefault_ForTenantWithoutBranding()
    {
        var body = await Client("dev-viewer").GetFromJsonAsync<JsonObject>("/api/hprp/branding?tenant=Hosp-NoFile");
        Assert.Equal("hosp-nofile", body!["tenantCode"]!.GetValue<string>());
        Assert.False(body["ownProfile"]!.GetValue<bool>());
        Assert.Equal("hosp-nofile", body["displayName"]!.GetValue<string>());
    }

    [Fact]
    public async Task Put_SetsAndClears_SectionHeaderColor_ForAnyTenant()
    {
        var admin = Client("dev:alice");
        var put = await admin.PutAsJsonAsync("/api/hprp/branding/style?tenant=tenant-demo-a", new { sectionHeaderBackground = "#aabbcc" });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var saved = await put.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("#AABBCC", saved!["style"]!["sectionHeaderBackground"]!.GetValue<string>());
        Assert.True(saved["ownProfile"]!.GetValue<bool>());

        // The tenant runtime endpoint (api/branding) sees the same value.
        var runtime = Client("dev:alice", "tenant-demo-a");
        var viaRuntime = await runtime.GetFromJsonAsync<JsonObject>("/api/branding");
        Assert.Equal("#AABBCC", viaRuntime!["style"]!["sectionHeaderBackground"]!.GetValue<string>());
        Assert.Equal("โรงพยาบาล Demo A", viaRuntime["displayName"]!.GetValue<string>());

        var cleared = await admin.PutAsJsonAsync("/api/hprp/branding/style?tenant=tenant-demo-a", new { sectionHeaderBackground = "" });
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var after = await admin.GetFromJsonAsync<JsonObject>("/api/hprp/branding?tenant=tenant-demo-a");
        Assert.Null(after!["style"]!["sectionHeaderBackground"]);
    }

    [Fact]
    public async Task Put_NewTenant_CreatesOwnProfile_FromDefault()
    {
        var admin = Client("dev:alice");
        var put = await admin.PutAsJsonAsync("/api/hprp/branding/style?tenant=hosp-fresh", new { sectionHeaderBackground = "#112233" });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.True(File.Exists(Path.Combine(_factory.BrandingRoot, "hosp-fresh.json")));
        var body = await admin.GetFromJsonAsync<JsonObject>("/api/hprp/branding?tenant=hosp-fresh");
        Assert.True(body!["ownProfile"]!.GetValue<bool>());
        Assert.Equal("hosp-fresh", body["displayName"]!.GetValue<string>());
        Assert.Equal("#112233", body["style"]!["sectionHeaderBackground"]!.GetValue<string>());
    }

    [Fact]
    public async Task Put_RejectsViewer_BadColor_AndBadTenant()
    {
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Client("dev-viewer").PutAsJsonAsync("/api/hprp/branding/style?tenant=tenant-demo-b", new { sectionHeaderBackground = "#000000" })).StatusCode);
        var admin = Client("dev:alice");
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PutAsJsonAsync("/api/hprp/branding/style?tenant=tenant-demo-b", new { sectionHeaderBackground = "blue" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PutAsJsonAsync("/api/hprp/branding/style?tenant=default", new { sectionHeaderBackground = "#000000" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PutAsJsonAsync("/api/hprp/branding/style?tenant=..%2Fx", new { sectionHeaderBackground = "#000000" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/hprp/branding")).StatusCode);
    }

    [Fact]
    public async Task LegacyPutStyle_Viewer_Is403_Admin_Is200_GetStaysOpen()
    {
        var viewer = await Client("dev-viewer", "tenant-demo-a")
            .PutAsJsonAsync("/api/branding/style", new { sectionHeaderBackground = "#123456" });
        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);

        var admin = Client("dev:alice", "tenant-demo-a");
        var put = await admin.PutAsJsonAsync("/api/branding/style", new { sectionHeaderBackground = "#654321" });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var body = await put.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("#654321", body!["style"]!["sectionHeaderBackground"]!.GetValue<string>());

        Assert.Equal(HttpStatusCode.OK, (await Client("dev-viewer", "tenant-demo-a").GetAsync("/api/branding")).StatusCode);
    }

    private HttpClient Client(string token, string? tenant = null)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Tenant-Code", tenant ?? "tenant-demo-a");
        return client;
    }

    /// <summary>Template DB factory with a temp copy of <c>assets/branding</c> (writes never touch the repo).</summary>
    public sealed class Factory : TemplateDbPdfApiWebApplicationFactory
    {
        public string BrandingRoot { get; } = Path.Combine(Path.GetTempPath(), "hprp-branding-" + Guid.NewGuid().ToString("N"));

        protected override void Configure(IWebHostBuilder builder)
        {
            Directory.CreateDirectory(BrandingRoot);
            foreach (var name in new[] { "default.json", "tenant-demo-a.json", "tenant-demo-b.json" })
                File.Copy(Root("assets", "branding", name), Path.Combine(BrandingRoot, name), overwrite: true);
            builder.UseSetting("HemoPdf:BrandingRootPath", BrandingRoot);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            try { Directory.Delete(BrandingRoot, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}