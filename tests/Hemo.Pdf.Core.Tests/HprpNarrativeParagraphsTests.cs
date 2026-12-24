using System.Text.Json;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;

namespace Hemo.Pdf.Core.Tests;

public class HprpNarrativeParagraphsTests
{
    [Fact]
    public void Resolve_UsesPackWhenNoBind()
    {
        var el = new HprpDesignerElement
        {
            Id = "n1",
            Type = HprpDesignerElementTypes.Narrative,
            Paragraphs =
            [
                new HprpNarrativeParagraph { Text = "A", Role = "title" },
                new HprpNarrativeParagraph { Text = "B" },
            ],
        };

        var result = HprpNarrativeParagraphs.Resolve(el, null);
        Assert.Equal(2, result.Count);
        Assert.Equal("A", result[0].Text);
    }

    [Fact]
    public void Resolve_MergesPackTitleWithBoundBody()
    {
        var el = new HprpDesignerElement
        {
            Id = "n1",
            Type = HprpDesignerElementTypes.Narrative,
            BindParagraphs = "$.bodyParagraphs",
            Paragraphs =
            [
                new HprpNarrativeParagraph { Text = "Doc title", Role = "title", Align = "center" },
                new HprpNarrativeParagraph { Text = "Pack body ignored" },
            ],
        };

        using var doc = JsonDocument.Parse("""
            { "bodyParagraphs": [ { "text": "Bound 1", "sub": false }, { "text": "Bound 2", "sub": true } ] }
            """);

        var result = HprpNarrativeParagraphs.Resolve(el, doc.RootElement);
        Assert.Equal(3, result.Count);
        Assert.Equal("Doc title", result[0].Text);
        Assert.Equal("title", result[0].Role);
        Assert.Equal("Bound 1", result[1].Text);
        Assert.Equal("Bound 2", result[2].Text);
        Assert.True(result[2].Sub);
    }

    [Fact]
    public void Slice_TakesFromAndCount()
    {
        var all = Enumerable.Range(0, 20)
            .Select(i => new HprpNarrativeParagraph { Text = $"p{i}" })
            .ToList();

        var first = HprpNarrativeParagraphs.Slice(all, new HprpChrome { ParagraphFrom = 0, ParagraphCount = 16 });
        Assert.Equal(16, first.Count);
        Assert.Equal("p0", first[0].Text);
        Assert.Equal("p15", first[^1].Text);

        var rest = HprpNarrativeParagraphs.Slice(all, new HprpChrome { ParagraphFrom = 16 });
        Assert.Equal(4, rest.Count);
        Assert.Equal("p16", rest[0].Text);
        Assert.Equal("p19", rest[^1].Text);
    }

    [Fact]
    public void Slice_PastEnd_ReturnsEmpty()
    {
        var all = new[] { new HprpNarrativeParagraph { Text = "only" } };
        var sliced = HprpNarrativeParagraphs.Slice(all, new HprpChrome { ParagraphFrom = 4 });
        Assert.Empty(sliced);
    }

    [Fact]
    public void Resolve_AppliesSliceAfterBind()
    {
        var el = new HprpDesignerElement
        {
            Id = "n-cont",
            Type = HprpDesignerElementTypes.Narrative,
            BindParagraphs = "$.bodyParagraphs",
            Chrome = new HprpChrome { ParagraphFrom = 16 },
        };

        var items = string.Join(",", Enumerable.Range(0, 20).Select(i => $"{{ \"text\": \"p{i}\" }}"));
        using var doc = JsonDocument.Parse($"{{ \"bodyParagraphs\": [ {items} ] }}");

        var result = HprpNarrativeParagraphs.Resolve(el, doc.RootElement);
        Assert.Equal(4, result.Count);
        Assert.Equal("p16", result[0].Text);
    }
}
