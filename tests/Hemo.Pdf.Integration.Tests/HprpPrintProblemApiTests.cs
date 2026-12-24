using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Hemo.Pdf.Application;
using Hemo.Pdf.Core.Abstractions;
using Hemo.Pdf.Core.Context;
using Hemo.Pdf.Core.Exceptions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hemo.Pdf.Integration.Tests;

/// <summary>Phase 4.5 (M4): print failures answer with a problem detail + one structured log line.</summary>
public class HprpPrintProblemApiTests : IClassFixture<HprpPrintProblemApiTests.ThrowingRendererFactory>
{
    private const string Id = "clinical-04-prescription";
    private readonly ThrowingRendererFactory _factory;

    public HprpPrintProblemApiTests(ThrowingRendererFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PrintFailure_Returns500Problem_WithTemplateVariantTenantRevisionAndCorrelationId_NoStack()
    {
        var admin = _factory.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "dev:goody");
        admin.DefaultRequestHeaders.Add("X-Tenant-Code", "hosp-print");
        var package = (await admin.GetFromJsonAsync<JsonObject>($"/api/hprp/packages/{Id}?scope=file"))!;
        var put = await admin.PutAsync($"/api/hprp/packages/{Id}?scope=tenant&tenant=hosp-print",
            HprpTemplateDbApiTests.Json(HprpTemplateDbApiTests.WithLabel(package, "PRINT")));
        Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());
        var saved = (await put.Content.ReadFromJsonAsync<JsonObject>())!;
        _factory.Armed = true;

        var response = await admin.PostAsJsonAsync("/api/pdf/generate", new
        {
            reportTemplateId = Id,
            tenantCode = "hosp-print",
            entityId = "e1",
            data = new { patientName = "A" },
        });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("boom-secret-detail", text);
        Assert.DoesNotContain("   at ", text);
        var problem = JsonNode.Parse(text)!.AsObject();
        Assert.Equal("print-failed", problem["code"]!.GetValue<string>());
        Assert.Equal(Id, problem["templateId"]!.GetValue<string>());
        Assert.Equal("default", problem["variant"]!.GetValue<string>());
        Assert.Equal("hosp-print", problem["tenant"]!.GetValue<string>());
        Assert.Equal("tenant:hosp-print", problem["source"]!.GetValue<string>());
        Assert.Equal(saved["revisionId"]!.GetValue<long>(), problem["revision"]!.GetValue<long>());
        var correlationId = problem["correlationId"]!.GetValue<string>();
        Assert.False(string.IsNullOrWhiteSpace(correlationId));
        Assert.Equal(correlationId, response.Headers.GetValues("X-Correlation-Id").Single());

        var line = Assert.Single(_factory.Logs, l => l.Contains("Print failed") && l.Contains(correlationId));
        Assert.Contains($"templateId={Id}", line);
        Assert.Contains("tenant=hosp-print", line);
        Assert.Contains($"revision={problem["revision"]}", line);
    }

    [Theory]
    [InlineData("db:clinical-01-hct-epo/default/tenant:hosp-a#r12", "default", "tenant:hosp-a", 12L)]
    [InlineData("db:clinical-03-hemodialysis-record/thai-ur/global#r3", "thai-ur", "global", 3L)]
    [InlineData("/app/assets/templates/reports/x/layout.json", "default", "file", null)]
    public void Describe_ParsesSourcePath(string source, string variant, string scope, long? revision)
    {
        var target = PdfPrintFailures.Describe("t", "hosp", null, source);
        Assert.Equal(variant, target.Variant);
        Assert.Equal(scope, target.Source);
        Assert.Equal(revision, target.Revision);
    }

    public sealed class ThrowingRendererFactory : TemplateDbPdfApiWebApplicationFactory
    {
        public ConcurrentQueue<string> Logs { get; } = new();

        /// <summary>Off while saving (the save-guard dry-render uses the same renderer), on for the print.</summary>
        public volatile bool Armed;

        protected override void Configure(IWebHostBuilder builder)
        {
            builder.ConfigureServices(services =>
            {
                services.AddScoped<IReportRendererFactory>(_ => new Throwing(this));
                services.AddSingleton<ILoggerProvider>(new ListLoggerProvider(Logs));
            });
        }

        private sealed class Throwing(ThrowingRendererFactory owner) : IReportRendererFactory, IReportRenderer
        {
            public IReportRenderer Create(string reportTemplateId) => this;

            public Task<byte[]> RenderReportAsync(PdfReportContext context, CancellationToken cancellationToken) =>
                owner.Armed
                    ? throw new InvalidOperationException("boom-secret-detail")
                    : Task.FromResult(new byte[] { 0x25, 0x50, 0x44, 0x46 });
        }
    }

    private sealed class ListLoggerProvider(ConcurrentQueue<string> sink) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new ListLogger(sink, categoryName);
        public void Dispose() { }

        private sealed class ListLogger(ConcurrentQueue<string> sink, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (category == "Hemo.Pdf.Print")
                    sink.Enqueue(formatter(state, exception));
            }
        }
    }
}
