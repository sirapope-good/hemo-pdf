using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;

namespace Hemo.Pdf.Core.Tests;

/// <summary>
/// assets/templates/schema/*.schema.json lists exactly the JSON keys the C# model reads (strict schemas use
/// additionalProperties:false, so a new model property needs a schema entry). Full JSON Schema validation of every
/// report runs outside dotnet (docs/HPRP.md, Phase 4) to avoid a NuGet dependency.
/// </summary>
public class HprpSchemaCoverageTests
{
    private static readonly string SchemaDir = Path.Combine(HprpTestAssets.TemplatesRoot(), "schema");

    [Theory]
    [InlineData("hprp-layout", "", typeof(HprpLayout))]
    [InlineData("hprp-layout", "properties/page", typeof(HprpPage))]
    [InlineData("hprp-layout", "$defs/designerElement", typeof(HprpDesignerElement))]
    [InlineData("hprp-layout", "$defs/designerBox", typeof(HprpDesignerBox))]
    [InlineData("hprp-layout", "$defs/absoluteWidget", typeof(HprpAbsoluteWidget))]
    [InlineData("hprp-layout", "$defs/libraryRef", typeof(Hemo.Pdf.Core.Hprp.Library.HprpLibraryRef))]
    [InlineData("hprp-manifest", "", typeof(HprpManifest))]
    public void SchemaKeys_MatchModel(string schema, string pointer, Type model)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(SchemaDir, schema + ".schema.json")));
        var node = doc.RootElement;
        foreach (var part in pointer.Split('/', StringSplitOptions.RemoveEmptyEntries))
            node = node.GetProperty(part);

        var schemaKeys = node.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var modelKeys = model.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name)
            .Where(n => n is not null)
            .Select(n => n!)
            .ToHashSet(StringComparer.Ordinal);

        var missing = modelKeys.Except(schemaKeys).ToList();
        Assert.True(missing.Count == 0, $"{schema} {pointer}: model keys missing in schema: {string.Join(", ", missing)}");
        // libraryRef accepts singular kinds too, but the key set is the same.
        Assert.Empty(schemaKeys.Except(modelKeys));
    }

    [Fact]
    public void LibrarySchema_References_LayoutDesignerElement()
    {
        var text = File.ReadAllText(Path.Combine(SchemaDir, "hprp-library.schema.json"));
        Assert.Contains("hprp-layout.json#/$defs/designerElement", text);
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(SchemaDir, "hprp-manifest.schema.json")));
        Assert.Equal(HprpEngine.CurrentVersion,
            manifest.RootElement.GetProperty("properties").GetProperty("engineVersion").GetProperty("maximum").GetInt32());
    }
}
