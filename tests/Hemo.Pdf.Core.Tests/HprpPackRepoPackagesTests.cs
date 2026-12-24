using Hemo.Pdf.Application.Hprp;
using Microsoft.Extensions.Options;
using Xunit;

namespace Hemo.Pdf.Core.Tests;

/// <summary>Re-packs repo <c>packages/</c> from <c>assets/templates</c> (keeps .hprp in sync with disk layouts).</summary>
// HEM-1074: these classes write or read repo packages/*.hprp; run them one at a time (parallel runs hit
// "file is being used by another process" while PackAllFromTemplatesAsync rewrites the files).
[Collection(RepoPackagesCollection.Name)]
public class HprpPackRepoPackagesTests
{
    [Fact]
    public async Task PackAll_WritesRepoPackagesFolder()
    {
        var templates = HprpTestAssets.TemplatesRoot();
        var packages = HprpTestAssets.RepoPackagesRoot();
        Assert.True(Directory.Exists(packages), packages);

        var options = Options.Create(new HprpTemplateOptions
        {
            RootPath = templates,
            PackagesRootPath = packages,
            PackagesWritePath = packages,
            EnableHprpStudioWrite = true,
        });
        var store = new FileHprpTemplateStore(options);
        var pack = new HprpPackService(options, store);

        var results = await pack.PackAllFromTemplatesAsync();
        Assert.NotEmpty(results);
        Assert.Contains(results, r => r.TemplateId.Contains("clinical-03", StringComparison.Ordinal)
            && r.Variant.Equals("thaiur", StringComparison.OrdinalIgnoreCase));
        Assert.All(results, r => Assert.True(File.Exists(r.OutputPath), r.OutputPath));
    }
}
