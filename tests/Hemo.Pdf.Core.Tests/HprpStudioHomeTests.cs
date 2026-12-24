using System.Text.Json;
using Hemo.Pdf.Application.Catalog;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Application.Hprp.Store;
using Hemo.Pdf.Application.Hprp.Studio;
using Hemo.Pdf.Branding;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;
using static Hemo.Pdf.Core.Tests.HprpTemplateDbTests;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// Phase 3 Studio home: enablement matrix (tenant &gt; default &gt; enabled), tenant directory, new blank template,
/// duplicate, sample stored with the revision, overview. SQLite always; Postgres when HEMO_PDF_TEST_PG is set.
/// </summary>
public class HprpStudioHomeTests
{
    private const string PatientData = "clinical-10-patient-data";
    private const string Prescription = "clinical-04-prescription";

    public static IEnumerable<object[]> Providers() => HprpTemplateDbTests.Providers();

    [Theory]
    [MemberData(nameof(Providers))]
    public void Enablement_TenantBeatsDefault_DefaultBeatsImplicit_AndIsAppendOnly(string provider)
    {
        using var h = Home.Create(provider);
        Assert.Equal(new HprpEnablementDecision(true, HprpEnablementSources.Implicit, null), h.Enablement.Evaluate("hosp-a", PatientData));

        h.Enablement.Set(PatientData, null, enabled: false, "alice", "off for all");
        var a = h.Enablement.Evaluate("HOSP-A", PatientData);
        Assert.False(a.Enabled);
        Assert.Equal(HprpEnablementSources.Default, a.Source);

        h.Enablement.Set(PatientData, "hosp-a", enabled: true, "bob");
        Assert.True(h.Enablement.IsEnabled("hosp-a", PatientData));
        Assert.Equal(HprpEnablementSources.Tenant, h.Enablement.Evaluate("hosp-a", PatientData).Source);
        Assert.False(h.Enablement.IsEnabled("hosp-b", PatientData));
        Assert.False(h.Enablement.IsEnabled(null, PatientData));
        Assert.True(h.Enablement.IsEnabled("hosp-b", Prescription));

        h.Enablement.Set(PatientData, "hosp-a", enabled: false, "carol");
        var log = h.Enablement.Log(PatientData, null, 50);
        Assert.Equal(3, log.Count);
        Assert.Equal(new[] { "carol", "bob", "alice" }, log.Select(e => e.CreatedBy));
        Assert.Single(h.Enablement.Log(PatientData, "default", 50));
        Assert.Equal(2, h.Enablement.Log(null, "hosp-a", 50).Count);
        Assert.Equal(2, h.Store.ListEnablementState().Count);

        Assert.Throws<PdfGenerationBadRequestException>(() => h.Enablement.Set("../x", null, true, "alice"));
        Assert.Throws<PdfGenerationBadRequestException>(() => h.Enablement.Set(PatientData, "Bad Tenant!", true, "alice"));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Catalog_HidesDisabledFromMenu_PerTenant(string provider)
    {
        using var h = Home.Create(provider);
        h.Enablement.Set(PatientData, "hosp-a", enabled: false, "alice");
        var catalog = new ReportCatalogService(h.Db.Layers, h.Enablement);

        var forA = catalog.GetCatalog("hosp-a");
        Assert.False(forA.Single(i => i.Id == PatientData).Enabled);
        Assert.DoesNotContain(catalog.GetCatalog("hosp-a", menuOnly: true), i => i.Id == PatientData);
        Assert.Contains(catalog.GetCatalog("hosp-b", menuOnly: true), i => i.Id == PatientData && i.Enabled);

        // Without the template DB nothing changes.
        Assert.All(new ReportCatalogService(h.Db.Layers).GetCatalog("hosp-a"), i => Assert.True(i.Enabled));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void TenantDirectory_UnionsBrandingManualRevisionsAndEnablement(string provider)
    {
        using var h = Home.Create(provider);
        h.Db.Edits.Save(Tenant(Prescription, "hosp-rev"), h.Db.Seed(Prescription), "alice");
        h.Enablement.Set(PatientData, "hosp-en", false, "alice");
        h.Tenants.Add("Hosp-Manual", "โรงพยาบาลทดสอบ", "alice");

        var list = h.Tenants.List();
        var codes = list.Select(t => t.TenantCode).ToList();
        Assert.Equal(new[] { "brand-a", "hosp-en", "hosp-manual", "hosp-rev" }, codes);
        Assert.Equal("Brand A Hospital", list.Single(t => t.TenantCode == "brand-a").DisplayName);
        Assert.Equal(new[] { HprpTenantSources.Branding }, list.Single(t => t.TenantCode == "brand-a").Sources);
        Assert.True(list.Single(t => t.TenantCode == "hosp-manual").Removable);
        Assert.False(list.Single(t => t.TenantCode == "hosp-rev").Removable);

        Assert.NotNull(h.Tenants.Remove("hosp-manual", "bob"));
        Assert.DoesNotContain(h.Tenants.List(), t => t.TenantCode == "hosp-manual");
        Assert.Null(h.Tenants.Remove("hosp-manual", "bob"));
        Assert.Throws<PdfGenerationBadRequestException>(() => h.Tenants.Add("default", null, "alice"));
        Assert.Throws<PdfGenerationBadRequestException>(() => h.Tenants.Add("no spaces", null, "alice"));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void TenantDirectory_HemoAdminMaster_WinsNames_AndCarriesStatus(string provider)
    {
        using var h = Home.Create(provider);
        h.Tenants.Add("hosp-manual", "ชื่อที่เพิ่มเอง", "alice");
        var master = new[]
        {
            new HemoAdminTenant("BRAND-A", "Brand A (master)", "active"),
            new HemoAdminTenant("hosp-manual", "Hospital Manual (master)", "suspended"),
            new HemoAdminTenant("hosp-new", null, "provisioning"),
            new HemoAdminTenant("bad code!", "ignored", "active"),
        };

        var list = h.Tenants.List(master);

        Assert.Equal(new[] { "brand-a", "hosp-manual", "hosp-new" }, list.Select(t => t.TenantCode));
        var brand = list.Single(t => t.TenantCode == "brand-a");
        Assert.Equal("Brand A (master)", brand.DisplayName);
        Assert.Equal(new[] { HprpTenantSources.Branding, HprpTenantSources.HemoAdmin }, brand.Sources);
        Assert.Equal("active", brand.Status);
        var manual = list.Single(t => t.TenantCode == "hosp-manual");
        Assert.Equal("Hospital Manual (master)", manual.DisplayName);
        Assert.Equal("suspended", manual.Status);
        Assert.True(manual.Removable);
        Assert.Equal(new[] { HprpTenantSources.HemoAdmin }, list.Single(t => t.TenantCode == "hosp-new").Sources);

        // Without the master list nothing changes (no status, local names).
        var local = h.Tenants.List();
        Assert.All(local, t => Assert.Null(t.Status));
        Assert.Equal("ชื่อที่เพิ่มเอง", local.Single(t => t.TenantCode == "hosp-manual").DisplayName);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void CreateBlank_SampleOnly_IsDesignerA4_StoredWithSample_DisabledAndHidden(string provider)
    {
        using var h = Home.Create(provider);
        var result = h.Templates.CreateBlank(new HprpBlankTemplateRequest
        {
            TemplateId = "custom-intake",
            DisplayName = "แบบฟอร์มรับผู้ป่วย",
            Orientation = "landscape",
        }, "alice");

        Assert.Equal(HprpStudioTemplateService.SampleOnly, result.DataSource);
        Assert.False(result.EnabledByDefault);
        Assert.NotEmpty(result.Warnings);
        Assert.Equal(1, result.Revision.Revision);

        var resolved = h.Db.Layers.Resolve("hosp-a", "custom-intake", null)!;
        Assert.Equal(HprpLayerScopes.Global, resolved.Layer);
        var package = resolved.Package;
        Assert.True(HprpValidator.Validate(package).IsValid);
        Assert.Equal(HprpLayoutModes.Designer, package.Manifest.LayoutMode);
        Assert.Equal("landscape", package.Layout.Page.Orientation);
        Assert.False(package.Manifest.Ui!.VisibleInMenu);
        Assert.Null(package.Manifest.Ui.ReportDataPath);
        Assert.Contains(package.Layout.Elements, e => e.Type == "page-of" && e.Band == "super-footer");
        Assert.Contains(package.Layout.Elements, e => e.Band == "header");

        var sample = h.Db.Layers.TryGetSample("hosp-a", "custom-intake");
        Assert.Equal("แบบฟอร์มรับผู้ป่วย", sample!.Value.GetProperty("title").GetString());
        Assert.False(h.Enablement.IsEnabled("hosp-a", "custom-intake"));

        var row = h.Templates.Overview().Single(r => r.Id == "custom-intake");
        Assert.Equal("new", row.Kind);
        Assert.Equal("db", row.Origin);
        Assert.Equal(HprpStudioTemplateService.SampleOnly, row.DataSource);
        Assert.True(row.HasSample);
        Assert.False(row.EnabledDefault);
        Assert.Equal("alice", row.LastRevision!.CreatedBy);

        Assert.Throws<HprpTemplateConflictException>(() =>
            h.Templates.CreateBlank(new HprpBlankTemplateRequest { TemplateId = "custom-intake" }, "alice"));
        Assert.Throws<HprpTemplateConflictException>(() =>
            h.Templates.CreateBlank(new HprpBlankTemplateRequest { TemplateId = PatientData }, "alice"));
        Assert.Throws<PdfGenerationBadRequestException>(() =>
            h.Templates.CreateBlank(new HprpBlankTemplateRequest { TemplateId = "x-a3", PaperSize = "A3" }, "alice"));
        Assert.Throws<PdfGenerationBadRequestException>(() =>
            h.Templates.CreateBlank(new HprpBlankTemplateRequest { TemplateId = "bad id" }, "alice"));
        Assert.Throws<PdfGenerationBadRequestException>(() =>
            h.Templates.CreateBlank(new HprpBlankTemplateRequest { TemplateId = "x-ds", DataSourceTemplateId = "clinical-01-hct-epo" }, "alice"));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void CreateBlank_ReusingReportData_PointsAtThatEndpoint_AndCopiesItsSample(string provider)
    {
        using var h = Home.Create(provider);
        var sources = h.Templates.DataSources();
        Assert.Equal(HprpStudioTemplateService.SampleOnly, sources[0].Kind);
        var option = sources.Single(s => s.TemplateId == PatientData);
        Assert.Equal("api/Patients/{patientId}/reports/clinical-10-patient-data/report-data", option.ReportDataPath);
        Assert.DoesNotContain(sources, s => s.TemplateId == "clinical-01-hct-epo");

        var result = h.Templates.CreateBlank(new HprpBlankTemplateRequest
        {
            TemplateId = "custom-patient",
            DisplayName = "Custom patient form",
            HeaderPreset = "clinical-header-thaiur",
            DataSourceTemplateId = PatientData,
        }, "alice");
        Assert.Equal("report:" + PatientData, result.DataSource);

        var package = h.Db.Layers.TryGetCached(null!, "custom-patient")!;
        Assert.Equal(option.ReportDataPath, package.Manifest.Ui!.ReportDataPath);
        Assert.True(package.Manifest.Ui.VisibleInMenu);
        Assert.Contains(package.Layout.Elements, e => e.Type == "header" && e.Preset == "clinical-header-thaiur");
        Assert.Equal(Application.ReportDataFetchKind.FormPatientByAdapter,
            Application.ReportDataFetchRegistry.Resolve("custom-patient", package.Manifest));
        Assert.Equal(option.ReportDataPath,
            Application.ReportDataFetchRegistry.ResolveFormReportDataPath(package.Manifest, "custom-patient"));
        Assert.True(h.Db.Layers.TryGetSample(null, "custom-patient")!.Value.TryGetProperty("demographics", out _));
        Assert.False(h.Enablement.IsEnabled("hosp-a", "custom-patient"));

        Assert.Throws<PdfGenerationBadRequestException>(() => h.Templates.CreateBlank(
            new HprpBlankTemplateRequest { TemplateId = "x-hdr", HeaderPreset = "no-such-header" }, "alice"));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Save_CarriesSampleForward_UnlessANewOneIsSent(string provider)
    {
        using var h = Home.Create(provider);
        h.Templates.CreateBlank(new HprpBlankTemplateRequest { TemplateId = "carry", DisplayName = "Carry" }, "alice");
        var key = Global("carry");
        var package = h.Db.Layers.TryGetCached(null!, "carry")!;

        var r2 = h.Db.Edits.Save(key, WithDisplayName(package, "Carry 2"), "bob");
        Assert.Equal("Carry", h.Db.Layers.TryGetSample(null, "carry")!.Value.GetProperty("title").GetString());
        Assert.DoesNotContain("sample data updated", r2.ChangeSummary);

        using var doc = JsonDocument.Parse("""{"title":"NEW SAMPLE"}""");
        var r3 = h.Db.Edits.Save(key, WithDisplayName(package, "Carry 3"), "bob", sample: doc.RootElement.Clone());
        Assert.Contains("sample data updated", r3.ChangeSummary);
        Assert.Equal("NEW SAMPLE", h.Db.Layers.TryGetSample(null, "carry")!.Value.GetProperty("title").GetString());

        // A tenant override starts from (and keeps) the global sample.
        h.Db.Edits.Save(Tenant("carry", "hosp-a"), package, "bob");
        Assert.Equal("NEW SAMPLE", h.Db.Layers.TryGetSample("hosp-a", "carry")!.Value.GetProperty("title").GetString());

        // Revert restores content including the sample of that revision.
        h.Db.Edits.Revert(r2.Id, "carol");
        Assert.Equal("Carry", h.Db.Layers.TryGetSample(null, "carry")!.Value.GetProperty("title").GetString());
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Duplicate_DesignerTemplate_KeepsDataEndpoint_RejectsComposition(string provider)
    {
        using var h = Home.Create(provider);
        var result = h.Templates.Duplicate(PatientData, new HprpDuplicateTemplateRequest { NewTemplateId = "patient-data-copy" }, "alice");
        Assert.Equal("report:" + PatientData, result.DataSource);
        var copy = h.Db.Layers.TryGetCached(null!, "patient-data-copy")!;
        var seed = h.Db.Seed(PatientData);
        Assert.Equal("patient-data-copy", copy.Manifest.Id);
        Assert.EndsWith("(สำเนา)", copy.Manifest.DisplayName);
        Assert.Equal(seed.Layout.Elements.Count, copy.Layout.Elements.Count);
        Assert.Equal("api/Patients/{patientId}/reports/clinical-10-patient-data/report-data", copy.Manifest.Ui!.ReportDataPath);
        Assert.NotNull(h.Db.Layers.TryGetSample(null, "patient-data-copy"));
        Assert.False(h.Enablement.IsEnabled("x", "patient-data-copy"));
        Assert.Contains("duplicated from clinical-10-patient-data", result.Revision.Note);

        Assert.Throws<HprpTemplateConflictException>(() =>
            h.Templates.Duplicate(PatientData, new HprpDuplicateTemplateRequest { NewTemplateId = "patient-data-copy" }, "alice"));
        Assert.Throws<PdfGenerationBadRequestException>(() =>
            h.Templates.Duplicate("clinical-03-hemodialysis-record", new HprpDuplicateTemplateRequest { NewTemplateId = "hd-copy" }, "alice"));
        Assert.Throws<KeyNotFoundException>(() =>
            h.Templates.Duplicate("no-such-template", new HprpDuplicateTemplateRequest { NewTemplateId = "nope-copy" }, "alice"));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Overview_ShowsLayers_LastEditor_TenantOverrides_AndVariants(string provider)
    {
        using var h = Home.Create(provider);
        var before = h.Templates.Overview();
        Assert.Contains(before, r => r.Kind == "variant");
        Assert.All(before, r => Assert.Null(r.LastRevision));
        Assert.Equal(LayeredHprpTemplateStore.FileLayer, before.Single(r => r.Id == Prescription).Layer);

        var seed = h.Db.Seed(Prescription);
        h.Db.Edits.Save(Global(Prescription), WithDisplayName(seed, "G"), "alice");
        h.Db.Edits.Save(Tenant(Prescription, "hosp-a"), WithDisplayName(seed, "A"), "bob");
        h.Db.Edits.Save(Tenant(Prescription, "hosp-b"), WithDisplayName(seed, "B"), "bob");
        h.Db.Edits.Reset(Tenant(Prescription, "hosp-b"), "carol");

        var row = h.Templates.Overview().Single(r => r.Id == Prescription);
        Assert.Equal(HprpLayerScopes.Global, row.Layer);
        Assert.Equal(1, row.GlobalRevision);
        Assert.Equal("G", row.DisplayName);
        Assert.Equal("hosp-a", Assert.Single(row.TenantOverrides).TenantCode);
        Assert.Equal("carol", row.LastRevision!.CreatedBy);
        Assert.Equal(HprpRevisionActions.Reset, row.LastRevision.Action);
        Assert.Equal("hosp-b", row.LastRevision.TenantCode);
        Assert.Equal("default", row.Kind);
        Assert.True(row.CanDuplicate);
    }

    [Fact]
    public void DeriveSchema_ListsNestedPaths()
    {
        using var doc = JsonDocument.Parse("""{"title":"t","header":{"patient":{"name":"n","age":3}},"rows":[{"a":1}]}""");
        var json = JsonSerializer.Serialize(HprpStudioTemplateService.DeriveSchema("x", doc.RootElement));
        Assert.Contains("\"path\":\"header.patient.name\"", json);
        Assert.Contains("\"path\":\"rows[].a\"", json);
        Assert.Contains("\"derivedFromSample\":true", json);
    }

    private static HprpLayerKey Tenant(string id, string tenant) =>
        HprpTemplateEditService.CreateKey(id, null, HprpLayerScopes.Tenant, tenant);

    private sealed class Home : IDisposable
    {
        private Home(TestDb db)
        {
            Db = db;
            var branding = Path.Combine(db.TempDir, "branding");
            System.IO.Directory.CreateDirectory(branding);
            File.WriteAllText(Path.Combine(branding, "default.json"), """{"tenantCode":"default"}""");
            File.WriteAllText(Path.Combine(branding, "brand-a.json"), """{"tenantCode":"brand-a","displayName":"Brand A Hospital"}""");
            Directory_ = new SqlHprpStudioDirectoryStore(db.Options);
            Enablement = new HprpTemplateEnablementService(Directory_, db.Options);
            Tenants = new HprpTenantDirectory(Directory_, db.Revisions,
                Microsoft.Extensions.Options.Options.Create(new BrandingOptions { RootPath = branding }));
            var pack = new HprpPackService(db.TemplateOptions, db.Layers);
            Templates = new HprpStudioTemplateService(db.Layers, db.Revisions, db.Edits, Enablement, pack,
                new HprpHeaderPresetStore(db.TemplateOptions));
        }

        public TestDb Db { get; }
        public SqlHprpStudioDirectoryStore Store => Directory_;
        public HprpTemplateEnablementService Enablement { get; }
        public HprpTenantDirectory Tenants { get; }
        public HprpStudioTemplateService Templates { get; }
        private SqlHprpStudioDirectoryStore Directory_ { get; }

        public static Home Create(string provider) => new(TestDb.Create(provider, migrate: true, cacheSeconds: 0));

        public void Dispose() => Db.Dispose();
    }
}
