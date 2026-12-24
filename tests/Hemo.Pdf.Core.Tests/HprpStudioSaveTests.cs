using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Core.Constants;
using Hemo.Pdf.Core.Exceptions;
using Hemo.Pdf.Core.Hprp;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// Studio Save must write where the store reads: the unpacked folder overrides packages/*.hprp,
/// so a Save that only writes the packed file is invisible after reload (HEM-1074).
/// </summary>
[Collection(RepoPackagesCollection.Name)] // HEM-1074: touches repo packages/*.hprp
public class HprpStudioSaveTests
{
    private const string Prescription = "clinical-04-prescription";

    [Fact]
    public async Task Save_SingleFolderReport_WritesFolder_AndReloadReturnsEdit()
    {
        var (pack, store, templates, packages) = CreateIsolated("save-single");
        var original = store.TryGetCached("local", Prescription)!;
        var edited = WithLabel(original, "en", "doctorUpdated", "Updated (save test):");

        var result = await pack.SaveToSourceAsync(edited, variant: null);

        var reportDir = Path.Combine(templates, HprpTemplatePaths.ReportsFolder, Prescription);
        Assert.Equal(Path.GetFullPath(reportDir), result.OutputPath);
        Assert.Equal("default", result.Variant);
        Assert.Contains("Updated (save test):", File.ReadAllText(Path.Combine(reportDir, "labels.en.json")));
        Assert.True(File.Exists(Path.Combine(reportDir, "sample.json")), "non-package files must be kept");
        Assert.Equal(Path.Combine(packages, Prescription + HprpEngine.FileExtension), result.PackagePath);
        Assert.True(File.Exists(result.PackagePath));

        store.Invalidate();
        var reloaded = store.TryGetCached("local", Prescription)!;
        Assert.Equal("Updated (save test):", reloaded.GetLabels("en")["doctorUpdated"]);
        Assert.Equal(original.GetLabels("th")["doctorUpdated"], reloaded.GetLabels("th")["doctorUpdated"]);

        using var stream = File.OpenRead(result.PackagePath);
        var packed = HprpPackageReader.ReadZip(stream, result.PackagePath);
        Assert.Equal("Updated (save test):", packed.GetLabels("en")["doctorUpdated"]);
    }

    [Fact]
    public async Task Save_KeepsThaiTextReadable_AndDropsRemovedLanguages()
    {
        var (pack, store, templates, _) = CreateIsolated("save-labels");
        var original = store.TryGetCached("local", Prescription)!;
        var thaiOnly = new HprpPackage
        {
            Manifest = original.Manifest,
            Layout = original.Layout,
            LabelsByLanguage = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["th"] = original.GetLabels("th"),
            },
        };

        var result = await pack.SaveToSourceAsync(thaiOnly, "default");

        Assert.False(File.Exists(Path.Combine(result.OutputPath, "labels.en.json")));
        var th = File.ReadAllText(Path.Combine(result.OutputPath, "labels.th.json"));
        Assert.Contains("อัปเดต:", th);
        Assert.DoesNotContain("\\u0E", th);
    }

    [Fact]
    public async Task Save_VariantReport_WritesVariantFolder_AndReloadReturnsEdit()
    {
        var (pack, store, templates, packages) = CreateIsolated("save-variant");
        var id = ClinicalReportCatalog.HemodialysisRecord;
        var original = store.TryGetCached("local", id, "thaiur")!;
        var edited = new HprpPackage
        {
            Manifest = WithDisplayName(original.Manifest, "THAIUR SAVE TEST"),
            Layout = original.Layout,
            LabelsByLanguage = original.LabelsByLanguage,
        };

        var result = await pack.SaveToSourceAsync(edited, "thaiur");

        var variantDir = Path.Combine(templates, HprpTemplatePaths.ReportsFolder, id, HprpTemplatePaths.VariantsFolder, "thaiur");
        Assert.Equal(Path.GetFullPath(variantDir), result.OutputPath);
        Assert.Equal(Path.Combine(packages, id + ".thaiur" + HprpEngine.FileExtension), result.PackagePath);

        store.Invalidate();
        Assert.Equal("THAIUR SAVE TEST", store.TryGetCached("local", id, "thaiur")!.Manifest.DisplayName);
        Assert.NotEqual("THAIUR SAVE TEST", store.TryGetCached("local", id, "rama")!.Manifest.DisplayName);
    }

    [Fact]
    public async Task Save_NonDefaultVariantOnSingleFolderReport_IsRejected()
    {
        var (pack, store, templates, _) = CreateIsolated("save-reject-variant");
        var original = store.TryGetCached("local", Prescription)!;

        await Assert.ThrowsAsync<PdfGenerationBadRequestException>(() => pack.SaveToSourceAsync(original, "rama"));
        Assert.False(Directory.Exists(Path.Combine(
            templates, HprpTemplatePaths.ReportsFolder, Prescription, HprpTemplatePaths.VariantsFolder)));
    }

    [Theory]
    [InlineData("../evil", null)]
    [InlineData("clinical-04-prescription", "../../x")]
    [InlineData("a/b", null)]
    public void ResolveSourceDirectory_RejectsUnsafeSegments(string templateId, string? variant)
    {
        var (pack, _, _, _) = CreateIsolated("save-traversal");
        Assert.Throws<PdfGenerationBadRequestException>(() => pack.ResolveSourceDirectory(templateId, variant));
    }

    [Fact]
    public void RelativeTemplatesPath_PrefersRepoCopyOverBinCopy()
    {
        var repo = HprpTemplatePaths.FindRepoRoot(AppContext.BaseDirectory);
        Assert.False(string.IsNullOrWhiteSpace(repo));

        // Resolve paths only: building a store here would read repo packages/ while other tests re-pack it.
        var templatesRoot = HprpDiskPaths.ResolveExistingOrConfigured("assets/templates");
        var packagesRead = HprpDiskPaths.ResolveExistingOrConfigured("packages");
        var packagesWrite = HprpDiskPaths.ResolvePackagesWriteRoot(new HprpTemplateOptions { PackagesRootPath = "packages" });

        Assert.Equal(Path.GetFullPath(Path.Combine(repo!, "assets/templates")), templatesRoot);
        Assert.Equal(Path.GetFullPath(Path.Combine(repo!, "packages")), packagesRead);
        Assert.Equal(packagesRead, packagesWrite);
    }

    private static HprpPackage WithLabel(HprpPackage source, string language, string key, string value)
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

    private static HprpManifest WithDisplayName(HprpManifest source, string displayName)
    {
        var node = System.Text.Json.JsonSerializer.SerializeToNode(source, HprpJson.Options)!.AsObject();
        node["displayName"] = displayName;
        return node.Deserialize<HprpManifest>(HprpJson.Options)!;
    }

    private static (HprpPackService Pack, FileHprpTemplateStore Store, string Templates, string Packages) CreateIsolated(string suffix)
    {
        var temp = Path.Combine(Path.GetTempPath(), "hprp-" + suffix + "-" + Guid.NewGuid().ToString("N"));
        var templates = Path.Combine(temp, "templates");
        var packages = Path.Combine(temp, "packages");
        CopyDirectory(HprpTestAssets.TemplatesRoot(), templates);
        Directory.CreateDirectory(packages);

        var options = Options.Create(new HprpTemplateOptions
        {
            RootPath = templates,
            PackagesRootPath = packages,
            PackagesWritePath = packages,
            EnableHprpStudioWrite = true,
        });
        var store = new FileHprpTemplateStore(options);
        return (new HprpPackService(options, store), store, templates, packages);
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(dir.Replace(source, target));

        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var dest = file.Replace(source, target);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }
    }
}
