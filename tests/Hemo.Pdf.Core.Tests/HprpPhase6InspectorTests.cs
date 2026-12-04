using System.Text.Json;
using Hemo.Pdf.Application.Hprp.Studio;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Xunit;

namespace Hemo.Pdf.Core.Tests;

/// <summary>HEM-1074 Phase 6: layers panel (hidden / locked) and field-picker descriptions.</summary>
public class HprpPhase6InspectorTests
{
    private static HprpDesignerElement El(string id, bool hidden = false, IReadOnlyList<HprpDesignerElement>? kids = null) => new()
    {
        Id = id,
        Type = kids is null ? "box-text" : "group",
        Box = new HprpDesignerBox { XMm = 0, YMm = 0, WMm = 50, HMm = 10 },
        Hidden = hidden,
        Children = kids,
    };

    [Fact]
    public void HiddenElements_NeverJoinFlow_WithOrWithoutData()
    {
        var elements = new[] { El("a"), El("b", hidden: true), El("g", kids: [El("c"), El("d", hidden: true)]) };

        foreach (var data in new JsonElement?[] { null, JsonDocument.Parse("{}").RootElement })
        {
            var kept = HprpDesignerOmit.FilterForFlow(elements, data);
            Assert.Equal(["a", "g"], kept.Select(e => e.Id));
            Assert.Equal(["c"], kept[1].Children!.Select(e => e.Id));
        }
    }

    [Fact]
    public void GroupWithOnlyHiddenChildren_IsDropped()
    {
        var kept = HprpDesignerOmit.FilterForFlow([El("g", kids: [El("x", hidden: true)])], null);
        Assert.Empty(kept);
    }

    [Fact]
    public void NoHiddenElements_ReturnsSameListInstance()
    {
        IReadOnlyList<HprpDesignerElement> elements = [El("a"), El("b")];
        Assert.Same(elements, HprpDesignerOmit.FilterForFlow(elements, null));
    }

    [Fact]
    public void HiddenAndLocked_RoundTrip_AndAreOmittedWhenFalse()
    {
        var on = JsonSerializer.Serialize(new HprpDesignerElement { Id = "a", Type = "box-text", Hidden = true, Locked = true }, HprpJson.Options);
        Assert.Contains("\"hidden\":true", on);
        Assert.Contains("\"locked\":true", on);
        var back = JsonSerializer.Deserialize<HprpDesignerElement>(on, HprpJson.Options)!;
        Assert.True(back.Hidden);
        Assert.True(back.Locked);
        Assert.True(back.WithBox(new HprpDesignerBox()).Hidden);
        Assert.True(back.WithChrome(null).Locked);

        var off = JsonSerializer.Serialize(new HprpDesignerElement { Id = "a", Type = "box-text" }, HprpJson.Options);
        Assert.DoesNotContain("hidden", off);
        Assert.DoesNotContain("locked", off);
    }

    [Fact]
    public void FieldDescriptions_FullPathWinsOverLeaf()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["hn"] = "HN",
            ["months.entries.hb"] = "Hb ของเดือน",
            ["hb"] = "Hb",
        };
        Assert.Equal("HN", HprpFieldDescriptions.Describe(map, "header.patient.hn", "hn"));
        Assert.Equal("Hb ของเดือน", HprpFieldDescriptions.Describe(map, "months[].entries[].hb", "hb"));
        Assert.Equal("Hb", HprpFieldDescriptions.Describe(map, "x.hb", "hb"));
        Assert.Null(HprpFieldDescriptions.Describe(map, "x.zzz", "zzz"));
        Assert.Null(HprpFieldDescriptions.Describe(null, "x.hn", "hn"));
    }

    [Fact]
    public void FieldExamples_AreShortAndNeverEchoImages()
    {
        using var doc = JsonDocument.Parse("""{"s":"%s","n":12.5,"b":true,"logoBase64":"iVBORw0KGgo","img":"data:image/png;base64,AAA","o":{}}""".Replace("%s", new string('ก', 60)));
        var r = doc.RootElement;
        var s = HprpFieldDescriptions.Example(r.GetProperty("s"), "s")!;
        Assert.Equal(40, s.Length);
        Assert.EndsWith("…", s);
        Assert.Equal("12.5", HprpFieldDescriptions.Example(r.GetProperty("n"), "n"));
        Assert.Equal("true", HprpFieldDescriptions.Example(r.GetProperty("b"), "b"));
        Assert.Equal("(รูปภาพ)", HprpFieldDescriptions.Example(r.GetProperty("logoBase64"), "logoBase64"));
        Assert.Equal("(รูปภาพ)", HprpFieldDescriptions.Example(r.GetProperty("img"), "img"));
        Assert.Null(HprpFieldDescriptions.Example(r.GetProperty("o"), "o"));
    }

    [Fact]
    public void ShippedDescriptionFile_LoadsAndCoversCommonFields()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "assets", "templates"));
        var map = HprpFieldDescriptions.Load(root);
        Assert.True(map.Count >= 100);
        foreach (var key in new[] { "hn", "title", "hb", "hct", "ktv", "dryWeight" })
            Assert.True(map.ContainsKey(key), key);
        Assert.Empty(HprpFieldDescriptions.Load(Path.Combine(root, "does-not-exist")));
    }

    [Fact]
    public void DeriveSchema_AddsDescriptionAndExample()
    {
        using var doc = JsonDocument.Parse("""{"header":{"patient":{"hn":"6512620"}},"rows":[{"a":1},{"a":2}]}""");
        var map = new Dictionary<string, string> { ["hn"] = "HN ผู้ป่วย" };
        var json = JsonSerializer.Serialize(HprpStudioTemplateService.DeriveSchema("x", doc.RootElement, map));
        Assert.Contains("\"description\":\"HN \\u0E1C", json);
        Assert.Contains("\"example\":\"6512620\"", json);
        Assert.Contains("\"example\":\"2 \\u0E23", json);
    }
}
