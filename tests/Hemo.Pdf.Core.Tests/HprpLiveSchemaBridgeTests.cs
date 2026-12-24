using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hemo.Pdf.Application;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Application.Hprp.Studio;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Library;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Core.Tests;

/// <summary>Fake Web.Api client: only GetRelativePathAsync (the schema endpoint) is used by the bridge.</summary>
public class FakeSchemaClient : DispatchProxy
{
    public Func<string, string?, string, JsonElement> Handler { get; set; } = (_, _, _) => throw new HttpRequestException("offline");
    public List<(string Path, string? Auth, string Tenant)> Calls { get; } = [];

    public static (IHemosheetReportDataClient Client, FakeSchemaClient Fake) Create()
    {
        var client = Create<IHemosheetReportDataClient, FakeSchemaClient>();
        return (client, (FakeSchemaClient)(object)client);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name != nameof(IHemosheetReportDataClient.GetRelativePathAsync))
            throw new NotSupportedException(targetMethod?.Name);
        var path = (string)args![0]!;
        var auth = (string?)args[1];
        var tenant = (string)args[2]!;
        Calls.Add((path, auth, tenant));
        try
        {
            return Task.FromResult(Handler(path, auth, tenant));
        }
        catch (Exception ex)
        {
            return Task.FromException<JsonElement>(ex);
        }
    }
}

internal sealed class ManualTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 17, 3, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

internal static class SchemaTestKit
{
    public static string RepoPath(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Hemo.Pdf.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine([dir!.FullName, .. parts]);
    }

    /// <summary>Real BE contract captured from GET api/Hemodialysis/report-data/schema (synthetic assessment master).</summary>
    public static JsonElement BackendFixture()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(RepoPath("tests", "js", "fixtures", "hemosheet-record.backend-schema.json")));
        return doc.RootElement.Clone();
    }

    public static HprpLiveSchemaBridge Bridge(IHemosheetReportDataClient client, bool serverFetch, HprpLiveSchemaCache? cache = null) =>
        new(client,
            Options.Create(new HemoPdfOptions { UseServerFetch = serverFetch, WebApi = new WebApiOptions { BaseUrl = "http://webapi.test" } }),
            cache ?? new HprpLiveSchemaCache());

    public static JsonElement? Sample(string? variant = null) =>
        HprpStudioSamplePayloads.TryLoad(HprpTestAssets.TemplatesRoot(), ClinicalReportCatalog.HemodialysisRecord, variant);

    public static IEnumerable<JsonObject> Flat(JsonNode? fields)
    {
        foreach (var f in (fields as JsonArray ?? []).OfType<JsonObject>())
        {
            yield return f;
            foreach (var c in Flat(f["children"]))
                yield return c;
        }
    }
}

/// <summary>HEM-1074 Phase 1: Hemo-PDF bridge to the BE live report-data schema (cache, refresh, fallback, computed).</summary>
public class HprpLiveSchemaBridgeTests
{
    [Fact]
    public async Task Live_UsesBackendSchema_AppendsComputedBranches_AndCaches()
    {
        var (client, fake) = FakeSchemaClient.Create();
        fake.Handler = (_, _, _) => SchemaTestKit.BackendFixture();
        var bridge = SchemaTestKit.Bridge(client, serverFetch: true);
        var request = new HprpLiveSchemaRequest { Authorization = "Bearer test-token", TenantCode = "qa", Sample = SchemaTestKit.Sample() };

        var schema = await bridge.GetHemosheetSchemaAsync(request, CancellationToken.None);

        Assert.Equal(HprpLiveSchemaBridge.BackendSchemaPath, Assert.Single(fake.Calls).Path);
        Assert.Equal(("Bearer test-token", "qa"), (fake.Calls[0].Auth, fake.Calls[0].Tenant));
        Assert.Equal("backend-live", (string?)schema["source"]);
        Assert.True((bool)schema["authoritative"]!);
        Assert.Equal(SchemaTestKit.BackendFixture().GetProperty("schemaVersion").GetString(), (string?)schema["schemaVersion"]);
        Assert.True((bool)schema["schemaStatus"]!["live"]!);
        var flat = SchemaTestKit.Flat(schema["fields"]).ToList();
        var name = flat.Single(f => (string?)f["path"] == "patient.name");
        Assert.Equal("backend", (string?)name["origin"]);
        var pre = flat.Single(f => (string?)f["path"] == "assessments.pre");
        Assert.Contains("edema", pre["dynamicKeys"]!.AsArray().Select(k => (string?)k));
        Assert.Contains(flat, f => (string?)f["path"] == "defaultForm" && (string?)f["origin"] == "computed");
        Assert.Contains(flat, f => (string?)f["path"] == "thaiur" && (string?)f["origin"] == "computed");
        Assert.Contains(flat, f => ((string?)f["path"])?.StartsWith("thaiur.", StringComparison.Ordinal) == true
            && f["dynamicKeys"] is JsonArray { Count: > 0 } && (bool?)f["dynamicKeysComplete"] == true);

        var again = await bridge.GetHemosheetSchemaAsync(request, CancellationToken.None);
        Assert.Single(fake.Calls);
        Assert.True((bool)again["schemaStatus"]!["cached"]!);

        await bridge.GetHemosheetSchemaAsync(new HprpLiveSchemaRequest { Authorization = "Bearer test-token", TenantCode = "qa", Refresh = true }, CancellationToken.None);
        Assert.Equal(2, fake.Calls.Count);

        await bridge.GetHemosheetSchemaAsync(new HprpLiveSchemaRequest { Authorization = "Bearer test-token", TenantCode = "other" }, CancellationToken.None);
        Assert.Equal(3, fake.Calls.Count); // cache is per tenant
    }

    [Fact]
    public async Task Cache_ExpiresAfterTtl()
    {
        var (client, fake) = FakeSchemaClient.Create();
        fake.Handler = (_, _, _) => SchemaTestKit.BackendFixture();
        var time = new ManualTime();
        var cache = new HprpLiveSchemaCache { Time = time };
        var bridge = SchemaTestKit.Bridge(client, serverFetch: true, cache);
        var request = new HprpLiveSchemaRequest { TenantCode = "qa" };

        await bridge.GetHemosheetSchemaAsync(request, CancellationToken.None);
        time.Now += cache.Ttl - TimeSpan.FromSeconds(1);
        await bridge.GetHemosheetSchemaAsync(request, CancellationToken.None);
        Assert.Single(fake.Calls);
        time.Now += TimeSpan.FromSeconds(2);
        await bridge.GetHemosheetSchemaAsync(request, CancellationToken.None);
        Assert.Equal(2, fake.Calls.Count);
    }

    [Fact]
    public async Task BackendDown_FallsBackToLocalModel_AndRemembersFailureBriefly()
    {
        var (client, fake) = FakeSchemaClient.Create();
        fake.Handler = (_, _, _) => throw new HttpRequestException("connection refused");
        var bridge = SchemaTestKit.Bridge(client, serverFetch: true);
        var request = new HprpLiveSchemaRequest { TenantCode = "qa", Sample = SchemaTestKit.Sample() };

        var schema = await bridge.GetHemosheetSchemaAsync(request, CancellationToken.None);

        Assert.Equal("local-model-fallback", (string?)schema["source"]);
        Assert.True((bool)schema["authoritative"]!);
        Assert.StartsWith("local-", (string?)schema["schemaVersion"]);
        Assert.Equal("backend-unreachable", (string?)schema["schemaStatus"]!["fallbackReason"]);
        Assert.Contains("connection refused", (string?)schema["schemaStatus"]!["backendError"]);
        var flat = SchemaTestKit.Flat(schema["fields"]).Select(f => (string?)f["path"]).ToHashSet();
        Assert.Contains("patient.name", flat);
        Assert.Contains("dialysisRecords", flat);
        Assert.Contains("defaultForm", flat);

        await bridge.GetHemosheetSchemaAsync(request, CancellationToken.None);
        Assert.Single(fake.Calls); // failure cached for FailureTtl, no hammering of Web.Api
    }

    [Fact]
    public async Task EmptyBackendResponse_FallsBack()
    {
        var (client, fake) = FakeSchemaClient.Create();
        fake.Handler = (_, _, _) => JsonDocument.Parse("{\"fields\":[]}").RootElement.Clone();
        var schema = await SchemaTestKit.Bridge(client, serverFetch: true)
            .GetHemosheetSchemaAsync(new HprpLiveSchemaRequest { TenantCode = "qa" }, CancellationToken.None);
        Assert.Equal("local-model-fallback", (string?)schema["source"]);
        Assert.Single(fake.Calls);
    }

    [Fact]
    public async Task ServerFetchOff_NeverCallsBackend_AndWorksWithoutSample()
    {
        var (client, fake) = FakeSchemaClient.Create();
        var schema = await SchemaTestKit.Bridge(client, serverFetch: false)
            .GetHemosheetSchemaAsync(new HprpLiveSchemaRequest(), CancellationToken.None);
        Assert.Empty(fake.Calls);
        Assert.Equal("local-model-fallback", (string?)schema["source"]);
        Assert.Equal("server-fetch-off", (string?)schema["schemaStatus"]!["fallbackReason"]);
        Assert.Contains(SchemaTestKit.Flat(schema["fields"]), f => (string?)f["path"] == "patient.hn");
    }

    [Fact]
    public async Task BackendFieldNamedLikeComputedRoot_IsReplacedByComputedBranch()
    {
        var (client, fake) = FakeSchemaClient.Create();
        fake.Handler = (_, _, _) =>
        {
            var node = JsonNode.Parse(SchemaTestKit.BackendFixture().GetRawText())!.AsObject();
            node["fields"]!.AsArray().Add(new JsonObject { ["path"] = "thaiur", ["type"] = "object", ["kind"] = "object" });
            return JsonSerializer.SerializeToElement(node);
        };
        var schema = await SchemaTestKit.Bridge(client, serverFetch: true)
            .GetHemosheetSchemaAsync(new HprpLiveSchemaRequest { TenantCode = "qa" }, CancellationToken.None);
        var roots = (schema["fields"] as JsonArray)!.OfType<JsonObject>().Where(f => (string?)f["path"] == "thaiur").ToList();
        Assert.Equal("computed", (string?)Assert.Single(roots)["origin"]);
    }
}
