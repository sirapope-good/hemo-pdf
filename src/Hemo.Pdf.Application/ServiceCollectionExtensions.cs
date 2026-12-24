using Hemo.Pdf.Application.Catalog;
using Hemo.Pdf.Application.Guards;
using Hemo.Pdf.Application.Mock;
using Hemo.Pdf.Branding;
using Hemo.Pdf.Core.Abstractions;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Factory;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Layouts;
using Hemo.Pdf.Rendering;
using Hemo.Pdf.Sections.Abstractions;
using Hemo.Pdf.Sections.Footers;
using Hemo.Pdf.Sections.Headers;
using Hemo.Pdf.Sections.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hemo.Pdf.Application;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddHemoPdf(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(HemoPdfOptions.SectionName);
        services.Configure<HemoPdfOptions>(opts => section.Bind(opts));

        var options = section.Get<HemoPdfOptions>() ?? new HemoPdfOptions();

        services.Configure<BrandingOptions>(branding =>
        {
            branding.RootPath = options.BrandingRootPath;
        });

        services.Configure<Hprp.HprpTemplateOptions>(templates =>
        {
            templates.RootPath = options.TemplatesRootPath;
            templates.PackagesRootPath = options.PackagesRootPath;
            templates.EnableHprpStudioWrite = options.EnableHprpStudioWrite;
        });

        services.AddSingleton<IPdfRenderer, QuestPdfRenderer>();
        services.AddMemoryCache();
        services.AddScoped<IPdfGenerationService, PdfGenerationService>();
        services.AddScoped<IReportPreviewService, ReportPreviewService>();
        services.AddScoped<IReportSignatureResolver, ReportSignatureResolver>();
        services.AddScoped<IPdfGenerationGuard, SignatureRequiredGuard>();
        services.AddScoped<ReportDataResolver>();
        services.AddScoped<ReportRequestPipeline>();

        services.AddScoped<TenantContextAccessor>();
        services.AddScoped<ITenantContextAccessor>(sp => sp.GetRequiredService<TenantContextAccessor>());

        services.AddSingleton<IBrandingStore, JsonFileBrandingStore>();
        services.AddScoped<IBrandingResolver, BrandingResolver>();
        services.Configure<Hprp.Store.HprpTemplateDbOptions>(section.GetSection("TemplateDb"));
        services.AddSingleton<Hprp.Store.HprpTemplateDbMigrator>();
        if (options.TemplateDb.Enabled)
        {
            // tenant override (DB) > edited default/variant (DB) > file seed (assets/templates, packages/)
            services.AddSingleton<Hprp.FileHprpTemplateStore>();
            services.AddSingleton<Hprp.Store.IHprpTemplateRevisionStore, Hprp.Store.SqlHprpTemplateRevisionStore>();
            // HEM-1074: report assignment (tenant → designer template) read by the layered store's resolver hook.
            services.AddSingleton<Hprp.Store.IHprpReportBindingStore, Hprp.Store.SqlHprpReportBindingStore>();
            services.AddSingleton<Hprp.Store.LayeredHprpTemplateStore>();
            services.AddSingleton<IHprpTemplateStore>(sp => sp.GetRequiredService<Hprp.Store.LayeredHprpTemplateStore>());
            services.AddSingleton<Hprp.Store.HprpTemplateEditService>();
            // HEM-1074: draft / publish (drafts never print) and Studio report assignment / save-as-new.
            services.AddSingleton<Hprp.Store.IHprpTemplateDraftStore, Hprp.Store.SqlHprpTemplateDraftStore>();
            services.AddSingleton<Hprp.Store.HprpTemplateDraftService>();
            services.AddSingleton<Hprp.Studio.HprpReportAssignmentService>();
            // Phase 3: Studio home (enablement matrix, tenant registry, blank/duplicate templates).
            services.AddSingleton<Hprp.Store.IHprpStudioDirectoryStore, Hprp.Store.SqlHprpStudioDirectoryStore>();
            services.AddSingleton<Hprp.Studio.HprpTemplateEnablementService>();
            services.AddSingleton<Hprp.Studio.HprpTenantDirectory>();
            services.AddSingleton<Hprp.Studio.HprpStudioTemplateService>();
            // Phase 4: shared library (DB over file seeds) + portable .hprp / seed export.
            services.AddSingleton<Hprp.Store.IHprpLibraryStore, Hprp.Store.SqlHprpLibraryStore>();
            services.AddSingleton<Hprp.Library.IHprpLibraryOverlay, Hprp.Library.HprpLibraryHeadCache>();
            services.AddSingleton<Hprp.Library.HprpLibraryService>();
            services.AddSingleton<Hprp.Library.HprpPortablePackageService>();
        }
        else
        {
            services.AddSingleton<IHprpTemplateStore, Hprp.FileHprpTemplateStore>();
        }
        services.AddSingleton<Hprp.HprpPackService>();
        services.AddSingleton<Hprp.HprpTablePresetStore>();
        services.AddSingleton<Hprp.HprpHeaderPresetStore>();
        services.AddSingleton<Hprp.HprpFragmentPresetStore>();
        services.AddSingleton<Hprp.HprpAdapterSchemaStore>();
        services.AddSingleton<IHprpTablePresetCatalog, Hprp.HprpTablePresetCatalog>();
        services.AddSingleton<IHprpHeaderPresetCatalog, Hprp.HprpHeaderPresetCatalog>();
        services.AddScoped<Hprp.HprpStudioPreviewService>();
        services.AddScoped<Hprp.HprpSaveGuard>();
        services.AddScoped<IReportCatalogService, ReportCatalogService>();

        // HEM-1074 Phase 7: HemoAdmin master tenant list (caller's token; off when HemoAdmin:BaseUrl is empty).
        services.AddSingleton<Hprp.Studio.HemoAdminTenantCache>();
        services.AddHttpClient<Hprp.Studio.IHemoAdminTenantSource, Hprp.Studio.HemoAdminTenantSource>();

        services.AddHttpClient<IHemosheetReportDataClient, HemosheetReportDataClient>(client =>
        {
            var baseUrl = options.WebApi.BaseUrl?.Trim();
            if (!string.IsNullOrWhiteSpace(baseUrl))
            {
                client.BaseAddress = new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/");
            }
        });

        // HEM-1074 live schema: BE report-data schema -> Studio bind picker / strict bind validation.
        services.AddSingleton<Hprp.Studio.HprpLiveSchemaCache>();
        services.AddScoped<Hprp.Studio.HprpLiveSchemaBridge>();

        if (options.UseMockServices)
        {
            services.AddScoped<ISignatureStore, MockSignatureStore>();
        }
        else
        {
            services.AddScoped<ISignatureStore, HemoproSignatureStore>();
        }

        services.AddScoped<ConfigurableHeaderSection>();
        services.AddScoped<HemosheetHeaderSection>();
        services.AddScoped<ConfigurableFooterSection>();
        services.AddScoped<HemosheetFooterSection>();

        services.AddScoped<ISectionResolver<IReportHeaderSection>>(sp =>
            new SectionResolver<IReportHeaderSection>(
                [
                    ("*", ClinicalReportCatalog.HemodialysisRecord, typeof(HemosheetHeaderSection)),
                ],
                sp,
                typeof(ConfigurableHeaderSection)));

        services.AddScoped<ISectionResolver<IReportFooterSection>>(sp =>
            new SectionResolver<IReportFooterSection>(
                [
                    ("*", ClinicalReportCatalog.HemodialysisRecord, typeof(HemosheetFooterSection)),
                ],
                sp,
                typeof(ConfigurableFooterSection)));

        services.AddTemplateServices();

        services.AddScoped<IReportRendererFactory>(sp =>
            new ReportRendererFactory(
                TemplateRegistration.GetRendererRegistrations(),
                sp,
                typeof(Layouts.Clinical.ClinicalDefaultReportRenderer)));

        services.AddScoped<IReportPreviewRendererFactory>(sp =>
            new ReportPreviewRendererFactory(
                TemplateReportPreviewRendererFactory.CreateRegistrations(),
                sp,
                typeof(Layouts.Preview.Generic.HprpReportPreviewRenderer)));

        return services;
    }
}
