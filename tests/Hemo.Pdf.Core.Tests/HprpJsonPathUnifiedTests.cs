using System.Text.Json;
using Hemo.Pdf.Core.Hprp;

namespace Hemo.Pdf.Core.Tests;

/// <summary>Review fix 4: one bind resolver for designer binds and config-table cells.</summary>
public class HprpJsonPathUnifiedTests
{
    private static readonly JsonElement Root = JsonDocument.Parse("""
        {
          "patient": { "name": "A", "Age": 55, "active": true, "deceased": false, "nick": null, "tags": ["x", "y"] },
          "months": [
            { "monthLabel": "Jan", "entries": [ { "hct": 30.5, "labIsHistorical": true }, { "hct": 31, "labIsHistorical": "TRUE" } ] },
            { "monthLabel": "Feb", "entries": [ { "hct": 29 } ] }
          ],
          "rows": [ { "a": "r0" }, { "a": "r1" } ]
        }
        """).RootElement;

    [Theory]
    [InlineData("$.patient.name", "A")]
    [InlineData("patient.name", "A")]
    [InlineData(".patient.name", "A")]
    [InlineData("$.PATIENT.NAME", "A")]
    [InlineData("$.patient.age", "55")]
    [InlineData("$.patient.active", "Yes")]
    [InlineData("$.patient.deceased", "No")]
    [InlineData("$.patient.nick", null)]
    [InlineData("$.patient.missing", null)]
    [InlineData("$.patient.tags[1]", "y")]
    [InlineData("$.patient.tags.length", "2")]
    [InlineData("$.months[1].entries[0].hct", "29")]
    [InlineData("$.months[].monthLabel", null)]
    [InlineData("$branding.sectionHeaderBackground", null)]
    [InlineData("", null)]
    public void Select_AsString(string path, string? expected) =>
        Assert.Equal(expected, HprpJsonPath.AsString(HprpJsonPath.Select(Root, path)));

    [Theory]
    [InlineData("months[].monthLabel", 1, 0, "Feb")]
    [InlineData("months[].entries[].hct", 0, 1, "31")]
    [InlineData("$.months[].entries[].hct", 0, 0, "30.5")]
    [InlineData("Months[].Entries[].HCT", 0, 0, "30.5")]
    [InlineData("months[*].entries[*].hct", 1, 0, "29")]
    [InlineData("months[].entries[].hct", 1, 5, null)]
    [InlineData("months[].entries[].labIsHistorical", 0, 0, "Yes")]
    public void ReadAt_TableWildcards(string path, int group, int slot, string? expected) =>
        Assert.Equal(expected, HprpJsonPath.ReadAt(Root, path, group, slot));

    [Fact]
    public void ReadAt_FreedomRow_TakesNonEntriesWildcard()
    {
        Assert.Equal("r1", HprpJsonPath.ReadAt(Root, "rows[].a", groupIndex: 0, slotIndex: 0, freedomRowIndex: 1));
        Assert.Equal("r0", HprpJsonPath.ReadAt(Root, "rows[].a", groupIndex: 0, slotIndex: 0));
    }

    [Fact]
    public void ReadBoolAt_TrueOrTrueString()
    {
        Assert.True(HprpJsonPath.ReadBoolAt(Root, "months[].entries[].labIsHistorical", 0, 0));
        Assert.True(HprpJsonPath.ReadBoolAt(Root, "months[].entries[].labIsHistorical", 0, 1));
        Assert.False(HprpJsonPath.ReadBoolAt(Root, "months[].entries[].labIsHistorical", 1, 0));
        Assert.False(HprpJsonPath.ReadBoolAt(Root, "patient.deceased", 0, 0));
    }

    [Fact]
    public void NonObjectRoot_ReadsNothing()
    {
        var arr = JsonDocument.Parse("[1,2]").RootElement;
        Assert.Null(HprpJsonPath.ReadAt(arr, "[0]"));
        Assert.Null(HprpJsonPath.Select(null, "$.a"));
    }
}
