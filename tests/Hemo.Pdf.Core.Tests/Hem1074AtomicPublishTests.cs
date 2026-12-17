using System.Data.Common;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Application.Hprp.Store;
using Hemo.Pdf.Application.Hprp.Studio;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Models.Hemosheet;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// HEM-1074 pre-staging: publishing a draft writes the revision AND closes the draft in one DB transaction.
/// Runs on SQLite always and on Postgres when HEMO_PDF_TEST_PG holds a connection string.
/// </summary>
[Collection(RepoPackagesCollection.Name)]
public class Hem1074AtomicPublishTests
{
    private const string Id = ClinicalReportCatalog.HemodialysisRecord;
    private const string Variant = "default-designer";

    public static IEnumerable<object[]> Providers() => HprpTemplateDbTests.Providers();

    [Theory]
    [MemberData(nameof(Providers))]
    public void Publish_WritesRevisionAndClosesDraft_Atomically_RetryCannotDuplicate(string provider)
    {
        using var env = Env.Create(provider);
        var key = HprpTemplateDbTests.Global(Id, Variant);
        var draft = env.Drafts.SaveDraft(key, HprpTemplateDbTests.WithDisplayName(env.Seed, "QA ATOMIC"), null, "alice", "wip");

        var published = env.Drafts.Publish(key, "bob", null);

        Assert.Equal(1, published.Revision);
        Assert.Equal(1, env.RevisionCount());
        Assert.Null(env.Drafts.GetPending(key));
        var marker = env.DraftStore.GetLatest(key)!;
        Assert.Equal(HprpDraftActions.Publish, marker.Action);
        Assert.Equal("published as r1", marker.Note);
        Assert.Equal("bob", marker.CreatedBy);
        Assert.True(marker.Id > draft.Id);
        Assert.Equal("QA ATOMIC", env.Layers.TryGetCached("any", Id, Variant)!.Manifest.DisplayName);

        // A retry of the same publish (e.g. client resend after a timeout) must not append a second revision.
        Assert.Throws<KeyNotFoundException>(() => env.Drafts.Publish(key, "bob", null));
        Assert.Throws<KeyNotFoundException>(() => env.Edits.Save(key, env.Seed, "bob", null, null,
            new HprpDraftClose { ExpectedDraftId = draft.Id, CreatedBy = "bob" }));
        Assert.Equal(1, env.RevisionCount());
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Publish_FailureInsideTransaction_RollsBack_NoStrayRevision_DraftStaysPending(string provider)
    {
        using var env = Env.Create(provider);
        var key = HprpTemplateDbTests.Global(Id, Variant);
        var draft = env.Drafts.SaveDraft(key, HprpTemplateDbTests.WithDisplayName(env.Seed, "QA ROLLBACK"), null, "alice", null);

        // Simulated crash AFTER the revision row was inserted: the publish-marker insert aborts inside the transaction.
        env.InstallPublishMarkerFailure();
        Assert.ThrowsAny<DbException>(() => env.Drafts.Publish(key, "bob", null));

        Assert.Equal(0, env.RevisionCount());
        Assert.Null(env.Revisions.GetHead(key));
        var pending = env.Drafts.GetPending(key);
        Assert.NotNull(pending);
        Assert.Equal(draft.Id, pending!.Id);
        Assert.Equal(env.Seed.Manifest.DisplayName, env.Layers.TryGetCached("any", Id, Variant)!.Manifest.DisplayName);

        // Retry after the fault clears: exactly one revision, draft closed.
        env.RemovePublishMarkerFailure();
        Assert.Equal(1, env.Drafts.Publish(key, "bob", null).Revision);
        Assert.Equal(1, env.RevisionCount());
        Assert.Null(env.Drafts.GetPending(key));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Publish_StaleOrClosedDraft_IsRejected_NothingWritten(string provider)
    {
        using var env = Env.Create(provider);
        var key = HprpTemplateDbTests.Global(Id, Variant);
        var first = env.Drafts.SaveDraft(key, HprpTemplateDbTests.WithDisplayName(env.Seed, "QA ONE"), null, "alice", null);
        var second = env.Drafts.SaveDraft(key, HprpTemplateDbTests.WithDisplayName(env.Seed, "QA TWO"), null, "alice", null);

        // Publishing what the user saw (draft #first) after someone saved a newer draft: conflict, no revision.
        Assert.Throws<HprpTemplateConflictException>(() => env.Edits.Save(key, env.Seed, "bob", null, null,
            new HprpDraftClose { ExpectedDraftId = first.Id, CreatedBy = "bob" }));
        Assert.Equal(0, env.RevisionCount());
        Assert.Equal(second.Id, env.Drafts.GetPending(key)!.Id);

        env.Drafts.Discard(key, "alice", null);
        Assert.Throws<KeyNotFoundException>(() => env.Edits.Save(key, env.Seed, "bob", null, null,
            new HprpDraftClose { ExpectedDraftId = second.Id, CreatedBy = "bob" }));
        Assert.Equal(0, env.RevisionCount());
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void ConcurrentPublishOfOneDraft_ExactlyOneRevision(string provider)
    {
        using var env = Env.Create(provider);
        var key = HprpTemplateDbTests.Global(Id, Variant);
        env.Drafts.SaveDraft(key, HprpTemplateDbTests.WithDisplayName(env.Seed, "QA RACE"), null, "alice", null);

        var outcomes = Enumerable.Range(0, 4).AsParallel().WithDegreeOfParallelism(4).Select(i =>
        {
            try { env.Drafts.Publish(key, "user" + i, null); return "ok"; }
            catch (KeyNotFoundException) { return "gone"; }
            catch (HprpTemplateConflictException) { return "conflict"; }
        }).ToList();

        Assert.Equal(1, outcomes.Count(o => o == "ok"));
        Assert.Equal(1, env.RevisionCount());
        Assert.Null(env.Drafts.GetPending(key));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void RoundTrip_SaveDraft_Publish_Bind_Resolve_Clear(string provider)
    {
        using var env = Env.Create(provider);
        var key = HprpTemplateDbTests.Global(Id, "thaiur-designer");
        var seed = env.Files.TryGetExact(Id, "thaiur-designer")!;
        env.Drafts.SaveDraft(key, HprpTemplateDbTests.WithDisplayName(seed, "QA ROUNDTRIP"), null, "alice", null);
        Assert.Equal(1, env.Drafts.Publish(key, "bob", null).Revision);

        env.Assignments.Assign("QA-HOSP", Id, new HprpAssignReportRequest { Variant = "thaiur-designer", Note = "qa" }, "alice");
        Assert.Equal("thaiur-designer", env.Layers.TryGetReportBinding("qa-hosp", Id));
        var eff = env.Assignments.Effective("qa-hosp", Id, "Default", Variant);
        Assert.Equal(("thaiur-designer", HemosheetTemplateSources.Binding), (eff.Variant, eff.Source));
        var resolved = HemosheetVariantResolver.Resolve(env.Layers, "qa-hosp", Id, HemosheetLayoutProfile.Default, null);
        Assert.Equal("thaiur-designer", resolved);
        Assert.Equal("QA ROUNDTRIP", env.Layers.TryGetCached("qa-hosp", Id, resolved)!.Manifest.DisplayName);

        env.Assignments.Clear("qa-hosp", Id, "bob", null);
        Assert.Null(env.Layers.TryGetReportBinding("qa-hosp", Id));
        Assert.Equal(Variant, env.Assignments.Effective("qa-hosp", Id, "Default", Variant).Variant);
        Assert.Equal(2, env.Assignments.Log("qa-hosp", Id, 10).Count);
    }

    private sealed class Env : IDisposable
    {
        private readonly HprpTemplateDbTests.TestDb _db;
        private readonly string _provider;

        private Env(string provider, HprpTemplateDbTests.TestDb db)
        {
            _provider = provider;
            _db = db;
            var bindings = new SqlHprpReportBindingStore(db.Options);
            Files = db.Files;
            Revisions = db.Revisions;
            Layers = new LayeredHprpTemplateStore(db.Files, db.Revisions, db.Options, null, bindings);
            Edits = new HprpTemplateEditService(db.Revisions, Layers);
            DraftStore = new SqlHprpTemplateDraftStore(db.Options);
            Drafts = new HprpTemplateDraftService(DraftStore, Edits);
            Assignments = new HprpReportAssignmentService(Layers, db.Revisions, bindings, Edits, new HprpPackService(db.TemplateOptions, Layers));
            Seed = Files.TryGetExact(Id, Variant)!;
        }

        public FileHprpTemplateStore Files { get; }
        public SqlHprpTemplateRevisionStore Revisions { get; }
        public LayeredHprpTemplateStore Layers { get; }
        public HprpTemplateEditService Edits { get; }
        public SqlHprpTemplateDraftStore DraftStore { get; }
        public HprpTemplateDraftService Drafts { get; }
        public HprpReportAssignmentService Assignments { get; }
        public HprpPackage Seed { get; }

        public static Env Create(string provider) =>
            new(provider, HprpTemplateDbTests.TestDb.Create(provider, migrate: true, cacheSeconds: 0));

        public int RevisionCount() => Revisions.Count(new HprpRevisionQuery());

        public void InstallPublishMarkerFailure()
        {
            if (_provider == HprpTemplateDbProviders.Postgres)
            {
                Exec("CREATE FUNCTION qa_fail_publish() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN "
                    + "RAISE EXCEPTION 'simulated crash during publish'; END $$");
                Exec("CREATE TRIGGER qa_fail_publish BEFORE INSERT ON hprp_template_drafts FOR EACH ROW "
                    + "WHEN (NEW.action = 'publish') EXECUTE FUNCTION qa_fail_publish()");
            }
            else
            {
                Exec("CREATE TRIGGER qa_fail_publish BEFORE INSERT ON hprp_template_drafts WHEN NEW.action = 'publish' "
                    + "BEGIN SELECT RAISE(ABORT, 'simulated crash during publish'); END");
            }
        }

        public void RemovePublishMarkerFailure() =>
            Exec(_provider == HprpTemplateDbProviders.Postgres
                ? "DROP TRIGGER qa_fail_publish ON hprp_template_drafts"
                : "DROP TRIGGER qa_fail_publish");

        private void Exec(string sql)
        {
            using DbConnection c = _provider == HprpTemplateDbProviders.Postgres
                ? new NpgsqlConnection(_db.Options.Value.ConnectionString)
                : new SqliteConnection(_db.Options.Value.ConnectionString);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        public void Dispose() => _db.Dispose();
    }
}
