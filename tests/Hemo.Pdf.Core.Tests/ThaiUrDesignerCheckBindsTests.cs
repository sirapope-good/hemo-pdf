using System.Globalization;
using System.Text.Json;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Layouts.Template04_Hemosheet;
using Hemo.Pdf.Sections.ThaiUr;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// HEM-1074: the thaiur-designer footer check lists bind <c>thaiur.postAssessment.&lt;list&gt;[name=&lt;key&gt;].yesNo</c>.
/// ThaiUrDesignerFields keys each row by the label's letters and digits only ("Muscle cramp" → "musclecramp"),
/// so a hyphenated key ("muscle-cramp") never resolves and the box never ticks. Every check bind must resolve,
/// and its Yes / No must equal what the C# ThaiUR footer ticks (ThaiUrData.Checked).
/// </summary>
[Collection(RepoPackagesCollection.Name)]
public class ThaiUrDesignerCheckBindsTests
{
    private const string TemplateId = "clinical-03-hemodialysis-record";

    public static TheoryData<string> Fixtures => new()
    {
        "thaiur", "hd-av", "hd-perm", "hdf-av", "empty-hd", "long", "no-ac",
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void ThaiUrDesigner_FooterCheckBinds_ResolveAndTickLikeCSharpForm(string fixture)
    {
        var layout = LoadThaiUrDesignerLayout();
        var data = File.ReadAllText(MockPath(fixture));
        using var doc = JsonDocument.Parse(data);
        var vm = HemosheetDataProvider.Map(doc.RootElement.Clone());
        var fields = ThaiUrDesignerFields.Build(vm);
        var root = new System.Text.Json.Nodes.JsonObject { ["thaiur"] = fields };
        using var enriched = JsonDocument.Parse(root.ToJsonString());

        var checks = layout.Elements.SelectMany(Flatten)
            .SelectMany(e => e.Segments ?? [])
            .Where(s => s.Bind?.Contains("thaiur.postAssessment.", StringComparison.Ordinal) == true)
            .Select(s => (Bind: s.Bind!, Label: s.Options?.FirstOrDefault()?.Label ?? ""))
            .Distinct()
            .ToList();
        Assert.Equal(42, checks.Count);

        var ticked = 0;
        foreach (var (bind, label) in checks)
        {
            var value = HprpJsonPath.Select(enriched.RootElement, bind);
            Assert.True(value is not null, $"{fixture}: {bind} ({label}) does not resolve");
            var yes = string.Equals(value!.Value.GetString(), "Yes", StringComparison.Ordinal);
            Assert.Equal(ThaiUrData.Checked(vm, label), yes);
            if (yes) ticked++;
        }

        // Fixtures with selected post-assessment options must tick at least one multi-word (formerly hyphenated) check.
        if (fixture is "thaiur" or "hd-av" or "long" or "no-ac")
            Assert.True(ticked > 0, $"{fixture}: no footer check ticked");
    }

    private static IEnumerable<HprpDesignerElement> Flatten(HprpDesignerElement e) =>
        new[] { e }.Concat((e.Children ?? []).SelectMany(Flatten));

    private static HprpLayout LoadThaiUrDesignerLayout()
    {
        var dir = Path.Combine(HprpTestAssets.TemplatesRoot(), "reports", TemplateId, "variants", "thaiur-designer");
        return JsonSerializer.Deserialize<HprpLayout>(
            File.ReadAllText(Path.Combine(dir, HprpPackageReader.LayoutFileName)), HprpJson.Options)!;
    }

    private static string MockPath(string fixture)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var file = Path.Combine(dir.FullName, "assets", "mock-data", $"template-04-hemosheet-{fixture}.json");
            if (File.Exists(file) && !dir.FullName.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                return file;
            dir = dir.Parent;
        }

        throw new FileNotFoundException("mock fixture not found: " + fixture);
    }
}
