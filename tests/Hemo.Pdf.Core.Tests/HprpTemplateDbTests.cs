using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Application.Hprp.Store;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// Template DB (Phase 2): resolution order tenant (DB) &gt; global (DB) &gt; file seed, append-only
/// revisions, revert/reset, idempotent migrations. Runs on SQLite always and on Postgres when
/// HEMO_PDF_TEST_PG holds a connection string.
/// </summary>
[Collection(RepoPackagesCollection.Name)] // HEM-1074: touches repo packages/*.hprp
public class HprpTemplateDbTests
{
    private const string Prescription = "clinical-04-prescription";
    private const string Hemosheet = ClinicalReportCatalog.HemodialysisRecord;

    public static IEnumerable<object[]> Providers()
    {
        yield return [HprpTemplateDbProviders.Sqlite];
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HEMO_PDF_TEST_PG")))
            yield return [HprpTemplateDbProviders.Postgres];
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Migrate_IsIdempotent_AndKeepsExistingRevisions(string provider)
    {
        using var db = TestDb.Create(provider);
        var first = db.Migrator.Migrate();
        Assert.Equal(new[] { 1, 2, 3, 4 }, first);

        var saved = db.Edits.Save(Global(Prescription), WithLabel(db.Seed(Prescription), "en", "doctorUpdated", "A"), "alice");

        Assert.Empty(db.Migrator.Migrate());
        Assert.Empty(new HprpTemplateDbMigrator(db.Options).Migrate());
        Assert.Equal(saved.Id, db.Revisions.GetHead(Global(Prescription))!.Id);
        Assert.Equal(1, db.Revisions.Count(new HprpRevisionQuery()));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Resolution_TenantOverride_Then_Global_Then_FileSeed(string provider)
    {
        using var db = TestDb.Create(provider, migrate: true);
        var seed = db.Seed(Prescription);
        Assert.Equal(LayeredHprpTemplateStore.FileLayer, db.Layers.Resolve("hosp-a", Prescription, null)!.Layer);

        db.Edits.Save(Global(Prescription), WithLabel(seed, "en", "doctorUpdated", "GLOBAL"), "alice");
        Assert.Equal("GLOBAL", Label(db.Layers.TryGetCached("hosp-a", Prescription), "doctorUpdated"));
        Assert.Equal("GLOBAL", Label(db.Layers.TryGetCached("hosp-b", Prescription), "doctorUpdated"));

        db.Edits.Save(Tenant(Prescription, "hosp-a"), WithLabel(seed, "en", "doctorUpdated", "TENANT-A"), "alice");
        var a = db.Layers.Resolve("HOSP-A", Prescription, null)!;
        Assert.Equal(HprpLayerScopes.Tenant, a.Layer);
        Assert.Equal("TENANT-A", Label(a.Package, "doctorUpdated"));
        Assert.Equal("GLOBAL", Label(db.Layers.TryGetCached("hosp-b", Prescription), "doctorUpdated"));
        Assert.True(db.Layers.HasTenantOverride("hosp-a", Prescription));
        Assert.False(db.Layers.HasTenantOverride("hosp-b", Prescription));
        Assert.Equal(HprpLayerScopes.Global,
            db.Layers.Resolve("hosp-a", Prescription, null, includeTenant: false)!.Layer);

        db.Edits.Reset(Tenant(Prescription, "hosp-a"), "alice");
        Assert.Equal("GLOBAL", Label(db.Layers.TryGetCached("hosp-a", Prescription), "doctorUpdated"));

        db.Edits.Reset(Global(Prescription), "alice");
        var back = db.Layers.Resolve("hosp-a", Prescription, null)!;
        Assert.Equal(LayeredHprpTemplateStore.FileLayer, back.Layer);
        Assert.Equal(Label(seed, "doctorUpdated"), Label(back.Package, "doctorUpdated"));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Resolution_Variant_FileVariantBeatsEditedDefault_TenantVariantOverrideWins(string provider)
    {
        using var db = TestDb.Create(provider, migrate: true);
        var rama = db.Files.TryGetExact(Hemosheet, "rama")!;
        var def = db.Files.TryGetExact(Hemosheet, "default")!;

        db.Edits.Save(Global(Hemosheet), WithDisplayName(def, "EDITED DEFAULT"), "alice");
        Assert.Equal("EDITED DEFAULT", db.Layers.TryGetCached("hosp-a", Hemosheet)!.Manifest.DisplayName);
        Assert.Equal(rama.Manifest.DisplayName, db.Layers.TryGetCached("hosp-a", Hemosheet, "rama")!.Manifest.DisplayName);

        db.Edits.Save(Tenant(Hemosheet, "hosp-a", "rama"), WithDisplayName(rama, "A RAMA"), "alice");
        Assert.Equal("A RAMA", db.Layers.TryGetCached("hosp-a", Hemosheet, "rama")!.Manifest.DisplayName);
        Assert.Equal(rama.Manifest.DisplayName, db.Layers.TryGetCached("hosp-b", Hemosheet, "rama")!.Manifest.DisplayName);

        // Unknown variant falls back to the default chain (edited default here).
        Assert.Equal("EDITED DEFAULT", db.Layers.TryGetCached("hosp-b", Hemosheet, "no-such-variant")!.Manifest.DisplayName);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Revisions_AreAppendOnly_RevertCreatesNewRevision(string provider)
    {
        using var db = TestDb.Create(provider, migrate: true);
        var seed = db.Seed(Prescription);
        var r1 = db.Edits.Save(Global(Prescription), WithLabel(seed, "en", "doctorUpdated", "ONE"), "alice", "first");
        var r2 = db.Edits.Save(Global(Prescription), WithLabel(seed, "en", "doctorUpdated", "TWO"), "bob");
        Assert.Equal(1, r1.Revision);
        Assert.Equal(2, r2.Revision);
        Assert.Contains("labels.en: changed doctorUpdated", r1.ChangeSummary);
        Assert.Equal("first", r1.Note);

        var r3 = db.Edits.Revert(r1.Id, "carol");
        Assert.Equal(3, r3.Revision);
        Assert.Equal(HprpRevisionActions.Revert, r3.Action);
        Assert.Equal(1, r3.SourceRevision);
        // Phase 4: a revert is a new write, so manifest.version moves on (content = r1 + bumped version).
        Assert.NotEqual(r1.ContentSha256, r3.ContentSha256);
        Assert.Equal(HprpPackageVersion.BumpPatch(HprpPackageVersion.FromChangeSummary(r2.ChangeSummary)),
            HprpPackageVersion.FromChangeSummary(r3.ChangeSummary));
        Assert.StartsWith("revert to r1:", r3.ChangeSummary);
        Assert.Equal("ONE", Label(db.Layers.TryGetCached("any", Prescription), "doctorUpdated"));

        // History is intact: r1, r2 still readable.
        Assert.Contains("TWO", db.Revisions.GetById(r2.Id)!.Content);
        Assert.Equal(3, db.Revisions.Count(new HprpRevisionQuery { TemplateId = Prescription }));
        Assert.Equal(1, db.Revisions.Count(new HprpRevisionQuery { CreatedBy = "BOB" }));
        Assert.Equal(3, db.Revisions.Count(new HprpRevisionQuery { Scope = HprpLayerScopes.Global }));
        Assert.Equal(0, db.Revisions.Count(new HprpRevisionQuery { Scope = HprpLayerScopes.Tenant }));
        var newestFirst = db.Revisions.List(new HprpRevisionQuery { TemplateId = Prescription });
        Assert.Equal(new[] { 3, 2, 1 }, newestFirst.Select(r => r.Revision));
        Assert.All(newestFirst, r => Assert.Null(r.Content));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Revisions_FilterByTenant_AndRevisionNumbersArePerLayer(string provider)
    {
        using var db = TestDb.Create(provider, migrate: true);
        var seed = db.Seed(Prescription);
        db.Edits.Save(Global(Prescription), WithLabel(seed, "en", "doctorUpdated", "G"), "alice");
        var a1 = db.Edits.Save(Tenant(Prescription, "hosp-a"), WithLabel(seed, "en", "doctorUpdated", "A"), "alice");
        var b1 = db.Edits.Save(Tenant(Prescription, "hosp-b"), WithLabel(seed, "en", "doctorUpdated", "B"), "alice");
        Assert.Equal(1, a1.Revision);
        Assert.Equal(1, b1.Revision);
        Assert.Equal(1, db.Revisions.Count(new HprpRevisionQuery { TenantCode = "HOSP-A" }));
        Assert.Equal(2, db.Revisions.Count(new HprpRevisionQuery { Scope = HprpLayerScopes.Tenant }));
        var from = DateTimeOffset.UtcNow.AddMinutes(-5);
        Assert.Equal(3, db.Revisions.Count(new HprpRevisionQuery { From = from, To = DateTimeOffset.UtcNow.AddMinutes(1) }));
        Assert.Equal(0, db.Revisions.Count(new HprpRevisionQuery { To = from }));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Revert_OfReset_And_ResetOfEmptyLayer_AreRejected(string provider)
    {
        using var db = TestDb.Create(provider, migrate: true);
        Assert.Throws<PdfGenerationBadRequestException>(() => db.Edits.Reset(Global(Prescription), "alice"));
        db.Edits.Save(Global(Prescription), db.Seed(Prescription), "alice");
        var reset = db.Edits.Reset(Global(Prescription), "alice");
        Assert.Throws<PdfGenerationBadRequestException>(() => db.Edits.Revert(reset.Id, "alice"));
        Assert.Throws<KeyNotFoundException>(() => db.Edits.Revert(999_999, "alice"));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void InvalidDbContent_IsSkipped_FallsBackToNextLayer(string provider)
    {
        using var db = TestDb.Create(provider, migrate: true);
        db.Revisions.Append(new HprpNewRevision
        {
            Key = Global(Prescription),
            Action = HprpRevisionActions.Save,
            Content = "{\"manifest\":{\"id\":\"clinical-04-prescription\",\"engineVersion\":999},\"layout\":{}}",
            CreatedBy = "test",
        });
        var resolved = db.Layers.Resolve("hosp-a", Prescription, null)!;
        Assert.Equal(LayeredHprpTemplateStore.FileLayer, resolved.Layer);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void OtherInstance_SeesWrite_AfterCacheExpiry(string provider)
    {
        using var db = TestDb.Create(provider, migrate: true, cacheSeconds: 0);
        var other = new LayeredHprpTemplateStore(db.Files, new SqlHprpTemplateRevisionStore(db.Options), db.Options);
        Assert.Equal(LayeredHprpTemplateStore.FileLayer, other.Resolve("x", Prescription, null)!.Layer);
        db.Edits.Save(Global(Prescription), WithLabel(db.Seed(Prescription), "en", "doctorUpdated", "SHARED"), "alice");
        Assert.Equal("SHARED", Label(other.TryGetCached("x", Prescription), "doctorUpdated"));
    }

    [Fact]
    public void Listings_IncludeGlobalEdits()
    {
        using var db = TestDb.Create(HprpTemplateDbProviders.Sqlite, migrate: true);
        db.Edits.Save(Global(Prescription), WithDisplayName(db.Seed(Prescription), "LISTED"), "alice");
        Assert.Contains(db.Layers.ListDefaultManifests(), m => m.DisplayName == "LISTED");
        Assert.Contains(db.Layers.ListCachedPackages(), p => p.Manifest.DisplayName == "LISTED"
            && p.SourcePath.StartsWith("db:clinical-04-prescription/default/global#r1", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("../x", null, "global", null)]
    [InlineData("clinical-04-prescription", "../../x", "global", null)]
    [InlineData("clinical-04-prescription", null, "tenant", null)]
    [InlineData("clinical-04-prescription", null, "tenant", "bad tenant!")]
    [InlineData("clinical-04-prescription", null, "everyone", null)]
    public void CreateKey_RejectsBadInput(string id, string? variant, string scope, string? tenant)
    {
        Assert.Throws<PdfGenerationBadRequestException>(() => HprpTemplateEditService.CreateKey(id, variant, scope, tenant));
    }

    [Fact]
    public void Save_RejectsManifestIdMismatch_AndInvalidPackage()
    {
        using var db = TestDb.Create(HprpTemplateDbProviders.Sqlite, migrate: true);
        Assert.Throws<PdfGenerationBadRequestException>(() =>
            db.Edits.Save(Global("clinical-07-lab"), db.Seed(Prescription), "alice"));
        Assert.Equal(0, db.Revisions.Count(new HprpRevisionQuery()));
    }

    internal static HprpLayerKey Global(string id, string? variant = null) =>
        HprpTemplateEditService.CreateKey(id, variant, "global", null);

    private static HprpLayerKey Tenant(string id, string tenant, string? variant = null) =>
        HprpTemplateEditService.CreateKey(id, variant, "tenant", tenant);

    private static string? Label(HprpPackage? package, string key) =>
        package?.GetLabels("en").TryGetValue(key, out var value) == true ? value : null;

    internal static HprpPackage WithLabel(HprpPackage source, string language, string key, string value)
    {
        var labels = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (lang, map) in source.LabelsByLanguage)
        {
            var copy = new Dictionary<string, string>(map, StringComparer.Ordinal);
            if (string.Equals(lang, language, StringComparison.OrdinalIgnoreCase))
                copy[key] = value;
            labels[lang] = copy;
        }

        return new HprpPackage { Manifest = source.Manifest, Layout = source.Layout, LabelsByLanguage = labels };
    }

    internal static HprpPackage WithDisplayName(HprpPackage source, string displayName)
    {
        var node = System.Text.Json.JsonSerializer.SerializeToNode(source.Manifest, HprpJson.Options)!.AsObject();
        node["displayName"] = displayName;
        var manifest = System.Text.Json.JsonSerializer.Deserialize<HprpManifest>(node.ToJsonString(), HprpJson.Options)!;
        return new HprpPackage { Manifest = manifest, Layout = source.Layout, LabelsByLanguage = source.LabelsByLanguage };
    }

    internal sealed class TestDb : IDisposable
    {
        private readonly string _temp;
        private readonly string? _pgSchema;
        private readonly string? _pgAdmin;

        private TestDb(string provider, int cacheSeconds)
        {
            _temp = Path.Combine(Path.GetTempPath(), "hprp-db-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_temp);
            string connectionString;
            if (provider == HprpTemplateDbProviders.Postgres)
            {
                _pgAdmin = Environment.GetEnvironmentVariable("HEMO_PDF_TEST_PG")!;
                _pgSchema = "t_" + Guid.NewGuid().ToString("N")[..12];
                using (var c = new NpgsqlConnection(_pgAdmin))
                {
                    c.Open();
                    using var cmd = c.CreateCommand();
                    cmd.CommandText = $"CREATE SCHEMA {_pgSchema}";
                    cmd.ExecuteNonQuery();
                }

                connectionString = new NpgsqlConnectionStringBuilder(_pgAdmin) { SearchPath = _pgSchema }.ConnectionString;
            }
            else
            {
                connectionString = $"Data Source={Path.Combine(_temp, "templates.db")};Pooling=False";
            }

            Options = Microsoft.Extensions.Options.Options.Create(new HprpTemplateDbOptions
            {
                Provider = provider,
                ConnectionString = connectionString,
                CacheSeconds = cacheSeconds,
            });
            var templateOptions = Microsoft.Extensions.Options.Options.Create(new HprpTemplateOptions
            {
                RootPath = HprpTestAssets.TemplatesRoot(),
                // Isolated, empty packages dir: other tests re-pack the repo packages/ in parallel.
                PackagesRootPath = Path.Combine(_temp, "packages"),
                PackagesWritePath = Path.Combine(_temp, "packages"),
            });
            TemplateOptions = templateOptions;
            Files = new FileHprpTemplateStore(templateOptions);
            Migrator = new HprpTemplateDbMigrator(Options);
            Revisions = new SqlHprpTemplateRevisionStore(Options);
            Layers = new LayeredHprpTemplateStore(Files, Revisions, Options);
            Edits = new HprpTemplateEditService(Revisions, Layers);
        }

        public IOptions<HprpTemplateDbOptions> Options { get; }
        public IOptions<HprpTemplateOptions> TemplateOptions { get; }
        public string TempDir => _temp;
        public FileHprpTemplateStore Files { get; }
        public HprpTemplateDbMigrator Migrator { get; }
        public SqlHprpTemplateRevisionStore Revisions { get; }
        public LayeredHprpTemplateStore Layers { get; }
        public HprpTemplateEditService Edits { get; }

        public HprpPackage Seed(string id) => Files.TryGetExact(id, null)!;

        public static TestDb Create(string provider, bool migrate = false, int cacheSeconds = 15)
        {
            var db = new TestDb(provider, cacheSeconds);
            if (migrate)
                db.Migrator.Migrate();
            return db;
        }

        public void Dispose()
        {
            if (_pgSchema is not null)
            {
                using var c = new NpgsqlConnection(_pgAdmin);
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = $"DROP SCHEMA IF EXISTS {_pgSchema} CASCADE";
                cmd.ExecuteNonQuery();
            }

            try { Directory.Delete(_temp, recursive: true); } catch (IOException) { }
        }
    }
}
