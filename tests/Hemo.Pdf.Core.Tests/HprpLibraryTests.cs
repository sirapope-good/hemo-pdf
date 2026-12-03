using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Application.Hprp.Library;
using Hemo.Pdf.Application.Hprp.Store;
using Hemo.Pdf.Application.Hprp.Studio;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Library;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// Shared library (HEM-1074 Phase 4): DB items over file seeds, revisions, archive, usage, portable .hprp
/// (embedded library + import conflicts), seed export round trip and package version bumps.
/// SQLite always; Postgres when HEMO_PDF_TEST_PG is set.
/// </summary>
public class HprpLibraryTests
{
    private const string Prescription = "clinical-04-prescription";
    private const string Review = "prescription-review-v1";

    public static IEnumerable<object[]> Providers() => HprpTemplateDbTests.Providers();

    [Theory]
    [MemberData(nameof(Providers))]
    public void Create_Save_Revert_IsAppendOnly_AndRenders(string provider)
    {
        using var lib = Lib.Create(provider);
        var r1 = lib.Library.Create(new HprpLibraryCreateRequest { Kind = "table", Id = "lab-mini", DisplayName = "ตารางแล็บ", Category = "table" }, "alice");
        Assert.Equal(1, r1.Revision);
        Assert.Equal("created (blank)", r1.ChangeSummary);
        Assert.Throws<HprpLibraryConflictException>(() =>
            lib.Library.Create(new HprpLibraryCreateRequest { Kind = "tables", Id = "lab-mini" }, "alice"));

        var r2 = lib.Library.Save("tables", "lab-mini", new HprpLibrarySaveRequest
        {
            Content = WithFirstColumnTitle(lib.Library.Get("tables", "lab-mini")!.Content, "HCT %"),
            Sample = JsonDocument.Parse("""{"rows":[{"a":1}]}""").RootElement,
        }, "bob");
        Assert.Equal(2, r2.Revision);
        Assert.Contains("sample data updated", r2.ChangeSummary);
        Assert.Equal("HCT %", lib.Tables.TryGet("lab-mini")!.Columns[0].Title);
        Assert.Equal("table", lib.Library.Get("tables", "lab-mini")!.Item.Category);
        Assert.Equal(1, lib.Library.Sample("tables", "lab-mini")!.Value.GetProperty("rows").GetArrayLength());

        var r3 = lib.Library.Revert(r1.Id, "carol");
        Assert.Equal(3, r3.Revision);
        Assert.Equal(HprpLibraryActions.Revert, r3.Action);
        Assert.Equal(r1.ContentSha256, r3.ContentSha256);
        Assert.NotEqual("HCT %", lib.Tables.TryGet("lab-mini")!.Columns[0].Title);
        Assert.Equal(3, lib.Library.CountRevisions(new HprpLibraryRevisionQuery { Kind = "tables", ItemId = "lab-mini" }));
        Assert.Contains("HCT %", lib.Library.Revision(r2.Id)!.Content);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void FileSeed_FirstEdit_BecomesDbItem_AndChangesEveryTemplateUsingIt(string provider)
    {
        using var lib = Lib.Create(provider);
        var before = lib.Library.List("tables").Single(i => i.Id == Review);
        Assert.Equal(HprpLibraryService.FileLayer, before.Layer);
        Assert.True(before.UsageCount >= 1);
        Assert.Contains(lib.Library.Usage("tables", Review), u => u.TemplateId == Prescription);

        var saved = lib.Library.Save("tables", Review, new HprpLibrarySaveRequest
        {
            Content = WithFirstColumnTitle(lib.Library.Get("tables", Review)!.Content, "วันที่ (DB)"),
        }, "alice");
        Assert.StartsWith("first DB edit of file seed", saved.ChangeSummary);
        Assert.Equal(HprpLibraryService.DbLayer, lib.Library.List("tables").Single(i => i.Id == Review).Layer);
        Assert.Equal("วันที่ (DB)", lib.Tables.LoadDictionary()[Review].Columns[0].Title);
        Assert.Equal("วันที่ (DB)", lib.Tables.TryGet(Review)!.Columns[0].Title);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Archive_HidesFromPickers_ButStillRenders_RestoreBringsBack(string provider)
    {
        using var lib = Lib.Create(provider);
        var archived = lib.Library.Archive("tables", Review, "alice");
        Assert.Equal(HprpLibraryStatuses.Archived, archived.Status);
        Assert.DoesNotContain(lib.Tables.ListAll(), p => p.Id == Review);
        Assert.DoesNotContain(lib.Library.List("tables"), i => i.Id == Review);
        Assert.Contains(lib.Library.List("tables", includeArchived: true), i => i.Id == Review && i.Status == HprpLibraryStatuses.Archived);
        Assert.True(lib.Tables.LoadDictionary().ContainsKey(Review));

        lib.Library.Restore("tables", Review, "alice");
        Assert.Contains(lib.Tables.ListAll(), p => p.Id == Review);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Duplicate_Categories_SeedImport(string provider)
    {
        using var lib = Lib.Create(provider);
        var dup = lib.Library.Duplicate("tables", Review, new HprpLibraryDuplicateRequest { NewId = "review-copy", Category = "table" }, "alice");
        Assert.Equal("review-copy", dup.ItemId);
        Assert.EndsWith("(สำเนา)", dup.DisplayName);
        Assert.True(HprpLibraryContent.SameContent(
            Strip(lib.Library.Get("tables", "review-copy")!.Content),
            Strip(lib.Library.Get("tables", Review)!.Content)));
        Assert.Throws<HprpLibraryConflictException>(() =>
            lib.Library.Duplicate("tables", Review, new HprpLibraryDuplicateRequest { NewId = "review-copy" }, "alice"));

        lib.Library.AddCategory("lab", "ผลแล็บ", "alice");
        Assert.Contains(lib.Library.Categories(), c => c.Code == "lab" && c.DisplayName == "ผลแล็บ");
        Assert.Contains(lib.Library.Categories(), c => c.Code == "footer");
        lib.Library.RemoveCategory("lab", "alice");
        Assert.DoesNotContain(lib.Library.Categories(), c => c.Code == "lab");

        var imported = lib.Library.ImportFileSeeds("alice");
        Assert.Empty(imported.Failed);
        Assert.Contains($"tables/{Review}", imported.Imported);
        Assert.Contains("headers/clinical-header-thaiur", imported.Imported);
        var again = lib.Library.ImportFileSeeds("alice");
        Assert.Empty(again.Imported);
        Assert.Equal(imported.Imported.Count, again.Skipped.Count(s => imported.Imported.Contains(s)));
        Assert.All(lib.Library.List(), i => Assert.Equal(HprpLibraryService.DbLayer, i.Layer));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Usage_FollowsDbTemplateLayers_AndFragmentLibraryRef(string provider)
    {
        using var lib = Lib.Create(provider);
        var seed = lib.Db.Seed(Prescription);
        var node = JsonSerializer.SerializeToNode(HprpStudioPackageDto.FromPackage(seed), HprpJson.Options)!.AsObject();
        var elements = node["layout"]!["elements"]!.AsArray();
        elements.Add(new JsonObject
        {
            ["id"] = "frag-1",
            ["type"] = "box-text",
            ["text"] = "x",
            ["x"] = 0, ["y"] = 0, ["w"] = 20, ["h"] = 5,
            ["libraryRef"] = new JsonObject { ["kind"] = "fragments", ["id"] = "copay-duo-v1" },
        });
        var edited = node.Deserialize<HprpStudioPackageDto>(HprpJson.Options)!.ToPackage();
        lib.Db.Edits.Save(HprpTemplateEditService.CreateKey(Prescription, null, HprpLayerScopes.Tenant, "hosp-a"), edited, "alice");

        var usage = lib.Library.Usage("fragments", "copay-duo-v1");
        Assert.Contains(usage, u => u.TemplateId == Prescription && u.TenantCode == "hosp-a" && u.Via.Contains("libraryRef"));
        Assert.True(lib.Library.Usage("tables", Review).Count >= 2); // file seed + tenant layer
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Export_EmbedsLibraryAndSample_RaisesEngineVersion(string provider)
    {
        using var lib = Lib.Create(provider);
        lib.Library.Save("tables", Review, new HprpLibrarySaveRequest
        {
            Content = WithFirstColumnTitle(lib.Library.Get("tables", Review)!.Content, "EDITED"),
        }, "alice");

        var export = await lib.Portable.ExportAsync(Prescription, null, null);
        Assert.Contains($"tables/{Review}", export.Embedded);
        Assert.Contains("headers/clinical-header-thaiur", export.Embedded);
        Assert.Empty(export.Missing);
        Assert.Equal(HprpEngine.EmbeddedLibraryVersion, export.EngineVersion);

        var package = HprpPackageReader.ReadZip(new MemoryStream(export.Bytes), "x.hprp");
        var table = package.EmbeddedLibrary.Single(e => e.Kind == "tables" && e.Id == Review);
        Assert.Equal("EDITED", table.Content.GetProperty("columns")[0].GetProperty("title").GetString());
        Assert.Equal(1, table.Revision);
        Assert.Equal(HprpLibraryContent.Hash(table.Content), table.ContentSha256);
        Assert.NotNull(package.Sample);
        Assert.Equal(2, package.Manifest.EngineVersion);

        var plain = await lib.Portable.ExportAsync(Prescription, null, null, embedLibrary: false);
        Assert.Empty(plain.Embedded);
        Assert.Equal(1, plain.EngineVersion);
        Assert.Empty(HprpPackageReader.ReadZip(new MemoryStream(plain.Bytes), "x.hprp").EmbeddedLibrary);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Import_Conflicts_NeedAChoice_KeepBoth_UseLibrary_Overwrite(string provider)
    {
        using var source = Lib.Create(provider);
        source.Library.Save("tables", Review, new HprpLibrarySaveRequest
        {
            Content = WithFirstColumnTitle(source.Library.Get("tables", Review)!.Content, "FROM-SOURCE"),
        }, "alice");
        var bytes = (await source.Portable.ExportAsync(Prescription, null, null)).Bytes;

        using var target = Lib.Create(provider);
        var package = target.Portable.Read(new MemoryStream(bytes), "p.hprp");
        var plan = target.Portable.Plan(package);
        Assert.Equal(HprpImportItemStatuses.Conflict, plan.Items.Single(i => i.Id == Review).Status);
        Assert.Equal(HprpImportItemStatuses.Same, plan.Items.Single(i => i.Id == "clinical-header-thaiur").Status);
        Assert.Equal(Review + "-imported", plan.Items.Single(i => i.Id == Review).KeepBothId);
        Assert.True(plan.TemplateExists);
        Assert.Empty(plan.Errors);

        var conflict = Assert.Throws<HprpImportConflictException>(() =>
            target.Portable.Import(package, new HprpImportRequest(), "bob", "p.hprp"));
        Assert.True(conflict.Plan.HasConflicts);

        // keep-both: library keeps its item, the embedded one is added under a new id, the template points at it.
        var keepBoth = target.Portable.Import(package, new HprpImportRequest { DefaultResolution = HprpImportResolutions.KeepBoth }, "bob", "p.hprp");
        Assert.Contains(keepBoth.Library, a => a.Id == Review && a.NewId == Review + "-imported");
        Assert.NotEqual("FROM-SOURCE", target.Tables.TryGet(Review)!.Columns[0].Title);
        Assert.Equal("FROM-SOURCE", target.Tables.TryGet(Review + "-imported")!.Columns[0].Title);
        var imported = target.Db.Layers.TryGetCached(null, Prescription)!;
        var refs = HprpLibraryReferences.Collect(imported.Layout, HprpHeaderPresetStore.CanonicalId);
        Assert.Contains(refs, r => r.Id == Review + "-imported");
        Assert.DoesNotContain(refs, r => r.Id == Review);
        Assert.False(keepBoth.CreatedTemplate);
        Assert.False(keepBoth.StartsDisabled);

        // use-library: nothing added; overwrite: new library revision with the embedded content.
        var useLibrary = target.Portable.Import(package, new HprpImportRequest
        {
            Resolutions = new(StringComparer.OrdinalIgnoreCase) { [$"tables/{Review}"] = HprpImportResolutions.UseLibrary },
        }, "bob", "p.hprp");
        Assert.Contains(useLibrary.Library, a => a.Id == Review && a.Action == HprpImportResolutions.UseLibrary);
        Assert.False(target.Library.Exists("tables", Review + "-imported-2"));

        target.Portable.Import(package, new HprpImportRequest { DefaultResolution = HprpImportResolutions.Overwrite }, "bob", "p.hprp");
        Assert.Equal("FROM-SOURCE", target.Tables.TryGet(Review)!.Columns[0].Title);
        Assert.Equal(HprpImportItemStatuses.Same, target.Portable.Plan(package).Items.Single(i => i.Id == Review).Status);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Import_NewTemplateId_StartsDisabled_AndAddsNewLibraryItems(string provider)
    {
        using var source = Lib.Create(provider);
        source.Library.Create(new HprpLibraryCreateRequest
        {
            Kind = "tables",
            Id = "only-in-source",
            Content = source.Library.Get("tables", Review)!.Content,
        }, "alice");
        var seed = source.Db.Seed(Prescription);
        var node = JsonSerializer.SerializeToNode(HprpStudioPackageDto.FromPackage(seed), HprpJson.Options)!.AsObject();
        foreach (var element in node["layout"]!["elements"]!.AsArray().OfType<JsonObject>())
        {
            if (element["presetId"]?.GetValue<string>() == Review)
                element["presetId"] = "only-in-source";
        }

        source.Db.Edits.Save(HprpTemplateEditService.CreateKey(Prescription, null, null, null),
            node.Deserialize<HprpStudioPackageDto>(HprpJson.Options)!.ToPackage(), "alice");
        var bytes = (await source.Portable.ExportAsync(Prescription, null, null)).Bytes;

        using var target = Lib.Create(provider);
        var package = target.Portable.Read(new MemoryStream(bytes), "p.hprp");
        Assert.Equal(HprpImportItemStatuses.New, target.Portable.Plan(package).Items.Single(i => i.Id == "only-in-source").Status);
        var result = target.Portable.Import(package, new HprpImportRequest { TargetTemplateId = "imported-prescription" }, "bob", "p.hprp");
        Assert.True(result.CreatedTemplate);
        Assert.True(result.StartsDisabled);
        Assert.False(target.Enablement.IsEnabled(null, "imported-prescription"));
        Assert.Equal("imported-prescription", target.Db.Layers.TryGetCached(null, "imported-prescription")!.Manifest.Id);
        Assert.NotNull(target.Tables.TryGet("only-in-source"));
        Assert.NotNull(target.Db.Layers.TryGetSample(null, "imported-prescription"));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Import_MissingReference_IsBlocked_UnlessAllowed(string provider)
    {
        using var lib = Lib.Create(provider);
        var seed = lib.Db.Seed(Prescription);
        var node = JsonSerializer.SerializeToNode(HprpStudioPackageDto.FromPackage(seed), HprpJson.Options)!.AsObject();
        foreach (var element in node["layout"]!["elements"]!.AsArray().OfType<JsonObject>())
        {
            if (element["presetId"]?.GetValue<string>() == Review)
                element["presetId"] = "does-not-exist";
        }

        var package = node.Deserialize<HprpStudioPackageDto>(HprpJson.Options)!.ToPackage();
        using var zip = new MemoryStream();
        await HprpPackageReader.WriteZipAsync(package, zip, CancellationToken.None);
        var read = lib.Portable.Read(new MemoryStream(zip.ToArray()), "m.hprp");
        var plan = lib.Portable.Plan(read);
        Assert.Contains("tables/does-not-exist", plan.Missing);
        Assert.Throws<PdfGenerationBadRequestException>(() => lib.Portable.Import(read, new HprpImportRequest(), "bob", "m.hprp"));
        var ok = lib.Portable.Import(read, new HprpImportRequest { AllowMissing = true }, "bob", "m.hprp");
        Assert.Equal(Prescription, ok.TemplateId);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Hprp_RoundTrip_ExportImportExport_IsEqual(string provider)
    {
        using var a = Lib.Create(provider);
        a.Library.Save("tables", Review, new HprpLibrarySaveRequest
        {
            Content = WithFirstColumnTitle(a.Library.Get("tables", Review)!.Content, "RT"),
        }, "alice");
        var seed = a.Db.Seed(Prescription);
        a.Db.Edits.Save(HprpTemplateEditService.CreateKey(Prescription, null, null, null), WithLabel(seed, "th", "doctorUpdated", "แพทย์ RT"), "alice");
        var first = await a.Portable.ExportAsync(Prescription, null, null);
        var seedVersion = seed.Manifest.Version;
        var bumped = HprpPackageVersion.BumpPatch(seedVersion);
        Assert.Equal(bumped, first.Version);

        using var b = Lib.Create(provider);
        var package = b.Portable.Read(new MemoryStream(first.Bytes), "rt.hprp");
        var imported = b.Portable.Import(package, new HprpImportRequest { DefaultResolution = HprpImportResolutions.Overwrite }, "bob", "rt.hprp");
        Assert.Contains($"version {seedVersion} → {bumped}", imported.Revision.ChangeSummary); // newer incoming version is kept
        var second = await b.Portable.ExportAsync(Prescription, null, null);

        var x = Entries(first.Bytes);
        var y = Entries(second.Bytes);
        Assert.Equal(x.Keys.OrderBy(k => k), y.Keys.OrderBy(k => k));
        foreach (var key in x.Keys.Where(k => k != "library/index.json"))
            Assert.True(x[key] == y[key], $"{key} differs after round trip");
        Assert.True(JsonNode.DeepEquals(WithoutRevisions(x["library/index.json"]), WithoutRevisions(y["library/index.json"])));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Seed_RoundTrip_ExportImportExport_IsEqual_AndUsesRepoLayout(string provider)
    {
        using var a = Lib.Create(provider);
        a.Library.Save("tables", Review, new HprpLibrarySaveRequest
        {
            Content = WithFirstColumnTitle(a.Library.Get("tables", Review)!.Content, "SEED"),
            Sample = JsonDocument.Parse("""{"x":"ตัวอย่าง"}""").RootElement,
        }, "alice");
        var key = HprpTemplateEditService.CreateKey(Prescription, null, null, null);
        var saved = a.Db.Edits.Save(key, WithLabel(a.Db.Seed(Prescription), "th", "doctorUpdated", "แพทย์ seed"), "alice");

        var seedA = a.Portable.ExportTemplateSeed(Prescription, null, saved.Id);
        Assert.Contains($"assets/templates/reports/{Prescription}/manifest.json", seedA.Files);
        Assert.Contains($"assets/templates/reports/{Prescription}/layout.json", seedA.Files);
        Assert.Contains($"assets/templates/reports/{Prescription}/labels.th.json", seedA.Files);
        Assert.Contains($"assets/templates/reports/{Prescription}/sample.json", seedA.Files);
        Assert.Contains($"assets/templates/presets/tables/{Review}.json", seedA.Files);
        Assert.Contains($"assets/templates/presets/samples/tables/{Review}.json", seedA.Files);
        Assert.DoesNotContain(seedA.Files, f => f.Contains("clinical-header-thaiur")); // unchanged file seed
        var entriesA = Entries(seedA.Bytes);
        Assert.Contains("แพทย์ seed", entriesA[$"assets/templates/reports/{Prescription}/labels.th.json"]); // readable Thai
        Assert.DoesNotContain("\r\n", entriesA[$"assets/templates/reports/{Prescription}/layout.json"]);

        var package = HprpPortablePackageService.ReadTemplateSeed(seedA.Bytes);
        Assert.Equal(HprpPackageVersion.BumpPatch(a.Db.Seed(Prescription).Manifest.Version), package.Manifest.Version);

        using var b = Lib.Create(provider);
        b.Library.Save("tables", Review, new HprpLibrarySaveRequest
        {
            Content = JsonDocument.Parse(entriesA[$"assets/templates/presets/tables/{Review}.json"]).RootElement,
            Sample = JsonDocument.Parse(entriesA[$"assets/templates/presets/samples/tables/{Review}.json"]).RootElement,
        }, "bob");
        b.Db.Edits.Save(key, package, "bob", sample: package.Sample);
        var seedB = b.Portable.ExportTemplateSeed(Prescription, null);
        var entriesB = Entries(seedB.Bytes);
        Assert.Equal(entriesA.Keys, entriesB.Keys);
        foreach (var file in entriesA.Keys)
            Assert.True(entriesA[file] == entriesB[file], $"{file} differs after seed round trip");

        Assert.Throws<PdfGenerationBadRequestException>(() =>
        {
            var tenant = a.Db.Edits.Save(HprpTemplateEditService.CreateKey(Prescription, null, HprpLayerScopes.Tenant, "hosp-a"), a.Db.Seed(Prescription), "alice");
            a.Portable.ExportTemplateSeed(Prescription, null, tenant.Id);
        });
    }

    [Fact]
    public void Library_SeedExport_WritesPresetLayout()
    {
        using var lib = Lib.Create(Hemo.Pdf.Application.Hprp.Store.HprpTemplateDbProviders.Sqlite);
        var seed = lib.Portable.ExportLibrarySeed("headers", "thaiur-header-v1");
        Assert.Contains("assets/templates/presets/headers/clinical-header-thaiur.json", seed.Files);
        Assert.EndsWith("-file.zip", seed.FileName);
        var r = lib.Library.Duplicate("headers", "clinical-header-thaiur", new HprpLibraryDuplicateRequest { NewId = "hdr-copy" }, "alice");
        var byRevision = lib.Portable.ExportLibrarySeed("headers", "hdr-copy", r.Id);
        Assert.Contains("assets/templates/presets/headers/hdr-copy.json", byRevision.Files);
    }

    [Fact]
    public void Version_Bumps_OnSaveAndRevert_KeepsDeliberateHigherVersion()
    {
        using var db = HprpTemplateDbTests.TestDb.Create(HprpTemplateDbProviders.Sqlite, migrate: true, cacheSeconds: 0);
        var key = HprpTemplateEditService.CreateKey(Prescription, null, null, null);
        var seed = db.Seed(Prescription);
        var v = HprpPackageVersion.Parse(seed.Manifest.Version);
        string Patch(int n) => $"{v[0]}.{v[1]}.{v[2] + n}";
        var r1 = db.Edits.Save(key, seed, "alice");
        Assert.EndsWith($"version {Patch(0)} → {Patch(1)}", r1.ChangeSummary);
        var r2 = db.Edits.Save(key, seed, "alice"); // stale editor copy still moves forward
        Assert.Equal(Patch(2), HprpPackageVersion.FromChangeSummary(r2.ChangeSummary));
        var r3 = db.Edits.Revert(r1.Id, "alice");
        Assert.Equal(Patch(3), HprpPackageVersion.FromChangeSummary(r3.ChangeSummary));
        var major = HprpPackageJson.WithVersion(seed, $"{v[0] + 1}.0.0");
        var r4 = db.Edits.Save(key, major, "alice");
        Assert.Equal($"{v[0] + 1}.0.0", HprpPackageVersion.FromChangeSummary(r4.ChangeSummary));
        Assert.Equal($"{v[0] + 1}.0.0", db.Layers.TryGetCached(null, Prescription)!.Manifest.Version);
        Assert.Equal(1, db.Layers.TryGetCached(null, Prescription)!.Manifest.EngineVersion);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------

    private static JsonElement WithFirstColumnTitle(JsonElement content, string title)
    {
        var node = JsonNode.Parse(content.GetRawText())!.AsObject();
        node["columns"]![0]!["title"] = title;
        return JsonSerializer.SerializeToElement(node);
    }

    private static JsonElement Strip(JsonElement content)
    {
        var node = JsonNode.Parse(content.GetRawText())!.AsObject();
        node.Remove("id");
        node.Remove("displayName");
        return JsonSerializer.SerializeToElement(node);
    }

    private static HprpPackage WithLabel(HprpPackage package, string lang, string key, string value)
    {
        var dto = HprpStudioPackageDto.FromPackage(package);
        if (!dto.Labels.TryGetValue(lang, out var map))
            dto.Labels[lang] = map = new Dictionary<string, string>();
        map[key] = value;
        return dto.ToPackage(package.SourcePath);
    }

    private static Dictionary<string, string> Entries(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        return archive.Entries.ToDictionary(
            e => e.FullName,
            e =>
            {
                using var reader = new StreamReader(e.Open());
                return reader.ReadToEnd();
            });
    }

    private static JsonNode WithoutRevisions(string indexJson)
    {
        var node = JsonNode.Parse(indexJson)!;
        var items = node as JsonArray ?? node["items"] as JsonArray ?? [];
        foreach (var item in items.OfType<JsonObject>())
            item.Remove("revision");
        return node;
    }

    private sealed class Lib : IDisposable
    {
        private Lib(HprpTemplateDbTests.TestDb db)
        {
            Db = db;
            Store = new SqlHprpLibraryStore(db.Options);
            Overlay = new HprpLibraryHeadCache(Store, db.Options);
            Tables = new HprpTablePresetStore(db.TemplateOptions, Overlay);
            Headers = new HprpHeaderPresetStore(db.TemplateOptions, Overlay);
            Fragments = new HprpFragmentPresetStore(db.TemplateOptions, Overlay);
            var pack = new HprpPackService(db.TemplateOptions, db.Layers);
            Library = new HprpLibraryService(Store, Overlay, Tables, Headers, Fragments, db.Layers, pack);
            Enablement = new HprpTemplateEnablementService(new SqlHprpStudioDirectoryStore(db.Options), db.Options);
            Portable = new HprpPortablePackageService(db.Layers, db.Revisions, db.Edits, Library, pack, Enablement);
        }

        public HprpTemplateDbTests.TestDb Db { get; }
        public SqlHprpLibraryStore Store { get; }
        public HprpLibraryHeadCache Overlay { get; }
        public HprpTablePresetStore Tables { get; }
        public HprpHeaderPresetStore Headers { get; }
        public HprpFragmentPresetStore Fragments { get; }
        public HprpLibraryService Library { get; }
        public HprpTemplateEnablementService Enablement { get; }
        public HprpPortablePackageService Portable { get; }

        public static Lib Create(string provider) => new(HprpTemplateDbTests.TestDb.Create(provider, migrate: true, cacheSeconds: 0));

        public void Dispose() => Db.Dispose();
    }
}
