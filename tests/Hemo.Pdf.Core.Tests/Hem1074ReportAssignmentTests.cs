using System.Text.Json;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Application.Hprp.Store;
using Hemo.Pdf.Application.Hprp.Studio;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Sections.ThaiUr;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// HEM-1074 custom report system: tenant → template binding (resolver order and fallback), "save as new template",
/// draft / publish, dialysis column guardrails and the profile-neutral binding catalog.
/// </summary>
public class Hem1074ReportAssignmentTests
{
    private const string Id = ClinicalReportCatalog.HemodialysisRecord;

    // ---------------- resolver order (binding → pdfLayoutVariant → baseline) ----------------

    [Fact]
    public void Resolve_Binding_WinsOverPdfLayoutVariantAndBaseline_AndIgnoresProfile()
    {
        var store = new FakeStore { Binding = "newclinic" };
        store.Add("newclinic", Custom("newclinic", "ThaiUr"));
        store.Add("default-designer", Designer("default-designer"));

        var selection = HemosheetVariantResolver.Select(store, "hosp-a", Id, HemosheetLayoutProfile.Default, "default-designer");
        Assert.Equal("newclinic", selection.Variant);
        Assert.Equal(HemosheetTemplateSources.Binding, selection.Source);
        Assert.Null(selection.BindingProblem);
        Assert.Empty(store.Problems);
    }

    [Fact]
    public void Resolve_NoBinding_UsesPdfLayoutVariant_ThenBaseline()
    {
        var store = new FakeStore();
        store.Add("default-designer", Designer("default-designer"));
        var a = HemosheetVariantResolver.Select(store, "t", Id, HemosheetLayoutProfile.Default, "default-designer");
        Assert.Equal(("default-designer", HemosheetTemplateSources.LayoutVariant), (a.Variant, a.Source));
        var b = HemosheetVariantResolver.Select(store, "t", Id, HemosheetLayoutProfile.ThaiUr, null);
        Assert.Equal(("thaiur", HemosheetTemplateSources.Baseline), (b.Variant, b.Source));
    }

    [Theory]
    [InlineData("missing")]           // not installed: the store falls back to another variant
    [InlineData("notdesigner")]       // sections layout
    [InlineData("norole")]            // custom template without the designer-variant role
    [InlineData("otheradapter")]      // wrong data contract
    [InlineData("../evil")]           // invalid key
    [InlineData("thaiur")]            // baseline names are not bindable
    public void Resolve_InvalidBinding_FallsBack_AndReportsProblem(string bound)
    {
        var store = new FakeStore { Binding = bound };
        store.Add("default-designer", Designer("default-designer"));
        store.Add("notdesigner", Custom("notdesigner", "Default", designer: false));
        store.Add("norole", Custom("norole", "Default", role: null));
        store.Add("otheradapter", Custom("otheradapter", "Default", adapter: "something-else"));

        var withVariant = HemosheetVariantResolver.Select(store, "hosp-a", Id, HemosheetLayoutProfile.Default, "default-designer");
        Assert.Equal("default-designer", withVariant.Variant);
        Assert.Equal(HemosheetTemplateSources.LayoutVariant, withVariant.Source);
        Assert.NotNull(withVariant.BindingProblem);

        var baseline = HemosheetVariantResolver.Select(store, "hosp-a", Id, HemosheetLayoutProfile.Rama, null);
        Assert.Equal(("rama", HemosheetTemplateSources.Baseline), (baseline.Variant, baseline.Source));
        Assert.Equal(2, store.Problems.Count);
        Assert.All(store.Problems, p => Assert.Equal(("hosp-a", Id), (p.Tenant, p.TemplateId)));
    }

    [Fact]
    public void Resolve_BindingLookupThrows_FallsBack()
    {
        var store = new FakeStore { ThrowOnBinding = true };
        var s = HemosheetVariantResolver.Select(store, "t", Id, HemosheetLayoutProfile.Default, null);
        Assert.Equal("default", s.Variant);
        Assert.Contains("lookup failed", s.BindingProblem);
    }

    [Fact]
    public void Resolve_CustomPdfLayoutVariant_NeedsProfileMatch_AllowListRemoved()
    {
        var store = new FakeStore();
        store.Add("newclinic", Custom("newclinic", "ThaiUr"));
        Assert.Equal("newclinic", HemosheetVariantResolver.Resolve(store, "t", Id, HemosheetLayoutProfile.ThaiUr, "NewClinic"));
        Assert.Equal("default", HemosheetVariantResolver.Resolve(store, "t", Id, HemosheetLayoutProfile.Default, "newclinic"));
    }

    [Theory]
    [InlineData("newclinic", true)]
    [InlineData("clinic_2", true)]
    [InlineData("default-designer", true)]
    [InlineData("default", false)]
    [InlineData("thaiur", false)]
    [InlineData("rama", false)]
    [InlineData("../x", false)]
    [InlineData("-x", false)]
    [InlineData("", false)]
    public void TemplateKey_Format(string raw, bool ok) =>
        Assert.Equal(ok, HemosheetVariantResolver.TryNormalizeTemplateKey(raw, out _));

    // ---------------- DB: bindings, save as new, drafts ----------------

    [Fact]
    public void Assign_Then_Print_UsesBinding_Clear_RestoresFallback_LogIsAppendOnly()
    {
        using var env = Env.Create();
        var svc = env.Assignments;
        Assert.Equal(HemosheetTemplateSources.Baseline, svc.Effective("hosp-a", Id, "Default", null).Source);

        svc.Assign("HOSP-A", Id, new HprpAssignReportRequest { Variant = "thaiur-designer", Note = "pilot" }, "alice");
        var eff = svc.Effective("hosp-a", Id, "Default", "default-designer");
        Assert.Equal(("thaiur-designer", HemosheetTemplateSources.Binding), (eff.Variant, eff.Source));
        Assert.Equal("thaiur-designer", env.Layers.TryGetReportBinding("hosp-a", Id));
        Assert.Null(env.Layers.TryGetReportBinding("hosp-b", Id));
        Assert.Equal("thaiur-designer", HemosheetVariantResolver.Resolve(env.Layers, "hosp-a", Id, HemosheetLayoutProfile.Default, null));
        Assert.Single(svc.List());

        svc.Clear("hosp-a", Id, "bob", null);
        Assert.Null(env.Layers.TryGetReportBinding("hosp-a", Id));
        Assert.Equal("default-designer", svc.Effective("hosp-a", Id, "Default", "default-designer").Variant);
        Assert.Empty(svc.List());
        Assert.Equal(2, svc.Log("hosp-a", Id, 10).Count);
        Assert.Throws<KeyNotFoundException>(() => svc.Clear("hosp-a", Id, "bob", null));
    }

    [Fact]
    public void Assign_RejectsBaselineUnknownAndUnsupportedReports()
    {
        using var env = Env.Create();
        var svc = env.Assignments;
        Assert.Throws<PdfGenerationBadRequestException>(() => svc.Assign("hosp-a", Id, new HprpAssignReportRequest { Variant = "thaiur" }, "a"));
        Assert.Throws<PdfGenerationBadRequestException>(() => svc.Assign("hosp-a", Id, new HprpAssignReportRequest { Variant = "nope" }, "a"));
        Assert.Throws<PdfGenerationBadRequestException>(() =>
            svc.Assign("hosp-a", "clinical-04-prescription", new HprpAssignReportRequest { Variant = "default-designer" }, "a"));
    }

    [Fact]
    public void SaveAsNew_FromDefaultDesigner_KeepsRoleAndDataContract_AndIsAssignable()
    {
        using var env = Env.Create();
        var source = env.Files.TryGetExact(Id, "default-designer")!;
        var result = env.Assignments.SaveAsNew(Id, new HprpSaveAsNewTemplateRequest
        {
            Key = "NewClinic",
            DisplayName = "New Clinic HD",
            AssignToTenant = "hosp-new",
        }, "alice");

        Assert.Equal("newclinic", result.Variant);
        Assert.Equal(HprpLayerScopes.Global, result.Scope);
        Assert.NotNull(result.Assignment);

        var copy = env.Layers.TryGetCached("hosp-new", Id, "newclinic")!;
        var m = copy.Manifest;
        Assert.Equal(Id, m.Id);
        Assert.Equal("newclinic", m.Variant);
        Assert.Equal("New Clinic HD", m.DisplayName);
        Assert.Equal(HprpManifestUi.RoleHemosheetDesignerVariant, m.Ui?.Role);
        Assert.Equal(HprpDataAdapterIds.HemosheetRecord, m.DataAdapter);
        Assert.True(HprpLayoutModes.IsDesigner(m));
        Assert.Equal(source.Manifest.LayoutKind, m.LayoutKind);
        Assert.Equal(source.Manifest.LayoutProfile, m.LayoutProfile);
        Assert.Equal("default-designer", m.Ui?.BasedOn);
        Assert.False(m.Ui?.VisibleInMenu ?? true);
        Assert.Equal(source.Layout.Elements.Select(e => e.Id), copy.Layout.Elements.Select(e => e.Id));
        Assert.True(HprpValidator.Validate(copy).IsValid);

        // Printing for the new tenant picks the copy without any HemoAdmin change; other tenants are unchanged.
        Assert.Equal("newclinic", HemosheetVariantResolver.Resolve(env.Layers, "hosp-new", Id, HemosheetLayoutProfile.Default, null));
        Assert.Equal("default", HemosheetVariantResolver.Resolve(env.Layers, "hosp-x", Id, HemosheetLayoutProfile.Default, null));
        Assert.Contains(env.Assignments.Assignable(Id), t => t.Variant == "newclinic" && !t.BuiltIn && t.BasedOn == "default-designer");
        Assert.Contains(env.Assignments.Assignable(Id), t => t.Variant == "thaiur-designer" && t.BuiltIn);
    }

    [Theory]
    [InlineData("default-designer")]
    [InlineData("thaiur")]
    [InlineData("Bad Key")]
    public void SaveAsNew_RejectsBuiltInAndInvalidKeys(string key)
    {
        using var env = Env.Create();
        Assert.Throws<PdfGenerationBadRequestException>(() =>
            env.Assignments.SaveAsNew(Id, new HprpSaveAsNewTemplateRequest { Key = key }, "alice"));
    }

    [Fact]
    public void SaveAsNew_ExistingKey_Conflicts_BaselineSource_Rejected()
    {
        using var env = Env.Create();
        env.Assignments.SaveAsNew(Id, new HprpSaveAsNewTemplateRequest { Key = "clinic-a" }, "alice");
        Assert.Throws<HprpTemplateConflictException>(() =>
            env.Assignments.SaveAsNew(Id, new HprpSaveAsNewTemplateRequest { Key = "clinic-a" }, "alice"));
        Assert.ThrowsAny<Exception>(() =>
            env.Assignments.SaveAsNew(Id, new HprpSaveAsNewTemplateRequest { Key = "clinic-b", SourceVariant = "thaiur" }, "alice"));
    }

    [Fact]
    public void SaveAsNew_TenantScoped_OnlyVisibleToThatTenant()
    {
        using var env = Env.Create();
        var r = env.Assignments.SaveAsNew(Id, new HprpSaveAsNewTemplateRequest
        {
            Key = "only-a", SourceVariant = "thaiur-designer", Scope = "tenant", TenantCode = "hosp-a", AssignToTenant = "hosp-a",
        }, "alice");
        Assert.Equal(HprpLayerScopes.Tenant, r.Scope);
        Assert.Equal("only-a", HemosheetVariantResolver.Resolve(env.Layers, "hosp-a", Id, HemosheetLayoutProfile.Default, null));
        Assert.Contains(env.Assignments.Assignable(Id, "hosp-a"), t => t.Variant == "only-a");
        Assert.DoesNotContain(env.Assignments.Assignable(Id, "hosp-b"), t => t.Variant == "only-a");
        Assert.Throws<PdfGenerationBadRequestException>(() =>
            env.Assignments.Assign("hosp-b", Id, new HprpAssignReportRequest { Variant = "only-a" }, "alice"));
    }

    [Fact]
    public void Draft_DoesNotPrint_UntilPublished_DiscardKeepsPublished_RevertStillWorks()
    {
        using var env = Env.Create();
        var key = HprpTemplateDbTests.Global(Id, "default-designer");
        var seed = env.Files.TryGetExact(Id, "default-designer")!;
        var original = seed.Manifest.DisplayName;

        var draft = env.Drafts.SaveDraft(key, HprpTemplateDbTests.WithDisplayName(seed, "DRAFT ONE"), null, "alice", "wip");
        Assert.True(draft.IsPending);
        Assert.Equal(original, env.Layers.TryGetCached("any", Id, "default-designer")!.Manifest.DisplayName);
        Assert.Equal("DRAFT ONE", env.Drafts.ReadPending(key).Body.ToPackage().Manifest.DisplayName);
        Assert.Single(env.Drafts.ListPending());

        var published = env.Drafts.Publish(key, "bob", null);
        Assert.Equal(1, published.Revision);
        Assert.Equal("DRAFT ONE", env.Layers.TryGetCached("any", Id, "default-designer")!.Manifest.DisplayName);
        Assert.Null(env.Drafts.GetPending(key));
        Assert.Empty(env.Drafts.ListPending());

        env.Drafts.SaveDraft(key, HprpTemplateDbTests.WithDisplayName(seed, "DRAFT TWO"), null, "alice", null);
        env.Drafts.Discard(key, "alice", null);
        Assert.Null(env.Drafts.GetPending(key));
        Assert.Equal("DRAFT ONE", env.Layers.TryGetCached("any", Id, "default-designer")!.Manifest.DisplayName);
        Assert.Throws<KeyNotFoundException>(() => env.Drafts.Publish(key, "bob", null));

        env.Edits.Reset(key, "carol");
        Assert.Equal(original, env.Layers.TryGetCached("any", Id, "default-designer")!.Manifest.DisplayName);
    }

    [Fact]
    public void Draft_ManifestIdMustMatch()
    {
        using var env = Env.Create();
        var other = env.Files.TryGetExact("clinical-04-prescription", null)!;
        Assert.Throws<PdfGenerationBadRequestException>(() =>
            env.Drafts.SaveDraft(HprpTemplateDbTests.Global(Id, "default-designer"), other, null, "alice", null));
    }

    // ---------------- dialysis column guardrails ----------------

    [Theory]
    [InlineData("thaiur-designer")]
    [InlineData("default-designer")]
    [InlineData("rama-designer")]
    public void ShippedDesignerSeeds_PassDialysisRules(string variant)
    {
        using var env = Env.Create();
        var issues = HprpLayoutRules.Check(env.Files.TryGetExact(Id, variant)!.Layout);
        Assert.DoesNotContain(issues, i => i.Code.StartsWith("dialysis-", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("thaiur.dialysis.hdRows", 12)]
    [InlineData("thaiur.dialysis.hdfRows", 14)]
    public void DialysisTable_CorrectPositionalColumns_Pass(string rows, int count)
    {
        var issues = HprpLayoutRules.Check(Dialysis(rows, Cols(count), Binds(rows, count)));
        Assert.DoesNotContain(issues, i => i.Code.StartsWith("dialysis-", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("thaiur.dialysis.hdRows", 11)]
    [InlineData("thaiur.dialysis.hdRows", 13)]
    [InlineData("thaiur.dialysis.hdfRows", 12)]
    public void DialysisTable_WrongColumnCount_IsRejected(string rows, int count)
    {
        var issues = HprpLayoutRules.Check(Dialysis(rows, Cols(count), []));
        var issue = Assert.Single(issues, i => i.Code == HprpLayoutIssueCodes.DialysisColumnCount);
        Assert.Equal("el-dialysis", issue.ElementId);
        Assert.Contains("คอลัมน์", issue.MessageTh);
    }

    [Fact]
    public void DialysisTable_ReorderedKeys_AreRejected()
    {
        var cols = Cols(12).ToList();
        (cols[2], cols[3]) = (cols[3], cols[2]);
        var issues = HprpLayoutRules.Check(Dialysis("thaiur.dialysis.hdRows", cols, []));
        Assert.Contains(issues, i => i.Code == HprpLayoutIssueCodes.DialysisColumnKey && i.Column == "c3");
    }

    [Fact]
    public void DialysisTable_BindingOnWrongColumn_IsRejected_DetectedFromBindingsAlone()
    {
        var binds = Binds("thaiur.dialysis.hdRows", 12).ToList();
        binds[4] = new HprpTableBinding { Path = "thaiur.dialysis.hdRows[].c4", Column = "c5", Context = HprpTableBindingContexts.FreedomRow };
        var issues = HprpLayoutRules.Check(Dialysis(null, Cols(12), binds));
        Assert.Contains(issues, i => i.Code == HprpLayoutIssueCodes.DialysisBindingPosition);
    }

    [Fact]
    public void NonDialysisTable_IsNotAffected()
    {
        var issues = HprpLayoutRules.Check(Dialysis("thaiur.vitals.rows", Cols(5), []));
        Assert.DoesNotContain(issues, i => i.Code.StartsWith("dialysis-", StringComparison.Ordinal));
    }

    // ---------------- F: profile-neutral binding catalog ----------------

    [Fact]
    public void ThaiUrFields_AreAvailableForADefaultProfilePayload()
    {
        var path = Path.Combine(HprpTestAssets.TemplatesRoot(), "reports", Id, "sample.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var data = doc.RootElement.Clone();
        var vm = Hemo.Pdf.Layouts.Template04_Hemosheet.HemosheetDataProvider.Map(data);
        var enriched = ThaiUrDesignerFields.Enrich(data, vm);
        var thaiur = enriched.GetProperty("thaiur");
        Assert.Equal(JsonValueKind.Array, thaiur.GetProperty("dialysis").GetProperty("hdRows").ValueKind);
        Assert.Equal(JsonValueKind.Object, thaiur.GetProperty("vitals").ValueKind);
        Assert.True(enriched.TryGetProperty("patient", out _));
    }

    // ---------------- helpers ----------------

    private static IReadOnlyList<HprpTableColumnDef> Cols(int n) =>
        Enumerable.Range(0, n).Select(i => new HprpTableColumnDef { Id = "c" + i, Title = "T" + i, Weight = 1 }).ToList();

    private static IReadOnlyList<HprpTableBinding> Binds(string rows, int n) =>
        Enumerable.Range(0, n)
            .Select(i => new HprpTableBinding { Path = rows + "[].c" + i, Column = "c" + i, Context = HprpTableBindingContexts.FreedomRow })
            .ToList();

    private static HprpLayout Dialysis(string? bindRows, IReadOnlyList<HprpTableColumnDef> cols, IReadOnlyList<HprpTableBinding> binds) => new()
    {
        Elements =
        [
            new HprpDesignerElement
            {
                Id = "el-dialysis",
                Type = HprpDesignerElementTypes.ConfigTable,
                BindRows = bindRows,
                TablePreset = new HprpTablePreset { Id = "inline", Columns = cols },
                Bindings = binds,
            },
        ],
    };

    private static HprpPackage Designer(string variant) => Custom(variant, "Default");

    private static HprpPackage Custom(string variant, string profile, bool designer = true,
        string? role = HprpManifestUi.RoleHemosheetDesignerVariant, string adapter = HprpDataAdapterIds.HemosheetRecord) => new()
    {
        Manifest = new HprpManifest
        {
            Id = Id,
            Variant = variant,
            LayoutMode = designer ? HprpLayoutModes.Designer : null,
            LayoutProfile = profile,
            DataAdapter = adapter,
            Ui = role is null ? null : new HprpManifestUi { Role = role },
        },
        Layout = new HprpLayout(),
    };

    private sealed class FakeStore : IHprpTemplateStore
    {
        private readonly Dictionary<string, HprpPackage> _packages = new(StringComparer.OrdinalIgnoreCase);

        public string? Binding { get; init; }
        public bool ThrowOnBinding { get; init; }
        public List<(string Tenant, string TemplateId, string Variant, string Problem)> Problems { get; } = [];

        public void Add(string variant, HprpPackage package) => _packages[variant] = package;

        public Task<HprpPackage?> GetAsync(string tenantCode, string templateId, CancellationToken cancellationToken = default) =>
            Task.FromResult<HprpPackage?>(null);

        public Task SaveTenantOverrideAsync(string tenantCode, string templateId, Stream zipStream, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task DeleteTenantOverrideAsync(string tenantCode, string templateId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public IReadOnlyList<HprpManifest> ListDefaultManifests() => [];

        public bool HasTenantOverride(string tenantCode, string templateId) => false;

        // Like the real store: an unknown variant falls back to the default package.
        public HprpPackage? TryGetCached(string tenantCode, string templateId, string? variant = null) =>
            variant is not null && _packages.TryGetValue(variant, out var p) ? p : Custom("default", "Default", designer: false);

        public string? TryGetReportBinding(string tenantCode, string templateId) =>
            ThrowOnBinding ? throw new InvalidOperationException("db down") : Binding;

        public void ReportBindingProblem(string tenantCode, string templateId, string variant, string problem) =>
            Problems.Add((tenantCode, templateId, variant, problem));
    }

    private sealed class Env : IDisposable
    {
        private readonly HprpTemplateDbTests.TestDb _db;

        private Env(HprpTemplateDbTests.TestDb db)
        {
            _db = db;
            var bindings = new SqlHprpReportBindingStore(db.Options);
            Files = db.Files;
            Layers = new LayeredHprpTemplateStore(db.Files, db.Revisions, db.Options, null, bindings);
            Edits = new HprpTemplateEditService(db.Revisions, Layers);
            Drafts = new HprpTemplateDraftService(new SqlHprpTemplateDraftStore(db.Options), Edits);
            Assignments = new HprpReportAssignmentService(Layers, db.Revisions, bindings, Edits, new HprpPackService(db.TemplateOptions, Layers));
        }

        public FileHprpTemplateStore Files { get; }
        public LayeredHprpTemplateStore Layers { get; }
        public HprpTemplateEditService Edits { get; }
        public HprpTemplateDraftService Drafts { get; }
        public HprpReportAssignmentService Assignments { get; }

        public static Env Create() => new(HprpTemplateDbTests.TestDb.Create(HprpTemplateDbProviders.Sqlite, migrate: true, cacheSeconds: 0));

        public void Dispose() => _db.Dispose();
    }
}
