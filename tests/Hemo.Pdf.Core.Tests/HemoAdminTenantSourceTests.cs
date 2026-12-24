using System.Net;
using System.Text;
using System.Text.Json;
using Hemo.Pdf.Application;
using Hemo.Pdf.Application.Hprp.Studio;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hemo.Pdf.Core.Tests;

/// <summary>HEM-1074 Phase 7: the HemoAdmin master tenant list (forwarded token, fail-open, cache).</summary>
public class HemoAdminTenantSourceTests
{
    private const string Body = """
        [
          { "tenantCode": "hosp-a", "displayName": "Hospital A", "status": "active" },
          { "TenantCode": "hosp-b", "DisplayName": "Hospital B", "Status": 2 },
          { "tenantCode": "hosp-gone", "displayName": "Gone", "status": "deleted" },
          { "tenantCode": "", "displayName": "no code" },
          "junk"
        ]
        """;

    [Fact]
    public void Parse_MapsCamelOrPascal_NumericStatus_AndSkipsDeleted()
    {
        using var doc = JsonDocument.Parse(Body);
        var tenants = HemoAdminTenantSource.Parse(doc.RootElement);

        Assert.Equal(
            new[]
            {
                new HemoAdminTenant("hosp-a", "Hospital A", "active"),
                new HemoAdminTenant("hosp-b", "Hospital B", "suspended"),
            },
            tenants);
        using var notArray = JsonDocument.Parse("""{"items":[]}""");
        Assert.Empty(HemoAdminTenantSource.Parse(notArray.RootElement));
    }

    [Fact]
    public async Task List_Off_WhenNoBaseUrl_AndNoToken_WithoutCallingHemoAdmin()
    {
        var handler = new Handler(HttpStatusCode.OK, Body);
        Assert.Equal(HemoAdminTenantStates.Off, (await Source(handler, baseUrl: "").ListAsync("t", default)).State);
        Assert.Equal(HemoAdminTenantStates.NoToken, (await Source(handler).ListAsync(" ", default)).State);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task List_ForwardsCallerToken_ToTenantsPath_AndCachesPerToken()
    {
        var handler = new Handler(HttpStatusCode.OK, Body);
        var cache = new HemoAdminTenantCache();
        var source = Source(handler, baseUrl: "http://hemoadmin.test:8600", cache);

        var result = await source.ListAsync("tok-1", default);
        Assert.Equal(HemoAdminTenantStates.Ok, result.State);
        Assert.Equal(new[] { "hosp-a", "hosp-b" }, result.Tenants!.Select(t => t.TenantCode));
        Assert.Equal("http://hemoadmin.test:8600/api/tenants", handler.LastUri);
        Assert.Equal("Bearer tok-1", handler.LastAuthorization);

        // The typed HttpClient source is transient; the singleton cache is shared across instances.
        await Source(handler, baseUrl: "http://hemoadmin.test:8600", cache).ListAsync("tok-1", default);
        Assert.Equal(1, handler.Calls);
        await source.ListAsync("tok-2", default);
        Assert.Equal(2, handler.Calls);
        Assert.Equal("Bearer tok-2", handler.LastAuthorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "[]")]
    [InlineData(HttpStatusCode.InternalServerError, "[]")]
    [InlineData(HttpStatusCode.OK, "{not json")]
    public async Task List_FailsOpen_AsErrorState(HttpStatusCode status, string body)
    {
        var result = await Source(new Handler(status, body)).ListAsync("tok", default);
        Assert.Equal(HemoAdminTenantStates.Error, result.State);
        Assert.Null(result.Tenants);
    }

    [Fact]
    public async Task List_Unreachable_IsErrorState()
    {
        var result = await Source(new Handler(throwOnSend: true)).ListAsync("tok", default);
        Assert.Equal(HemoAdminTenantStates.Error, result.State);
    }

    private static HemoAdminTenantSource Source(Handler handler, string baseUrl = "http://hemoadmin.test/", HemoAdminTenantCache? cache = null) =>
        new(new HttpClient(handler),
            Microsoft.Extensions.Options.Options.Create(new HemoPdfOptions
            {
                HemoAdmin = new HemoAdminApiOptions { BaseUrl = baseUrl, CacheSeconds = 60 },
            }),
            NullLogger<HemoAdminTenantSource>.Instance,
            cache ?? new HemoAdminTenantCache());

    private sealed class Handler(HttpStatusCode status = HttpStatusCode.OK, string body = "[]", bool throwOnSend = false)
        : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? LastUri { get; private set; }
        public string? LastAuthorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            LastUri = request.RequestUri?.ToString();
            LastAuthorization = request.Headers.Authorization?.ToString();
            if (throwOnSend)
                throw new HttpRequestException("connection refused");
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }
}