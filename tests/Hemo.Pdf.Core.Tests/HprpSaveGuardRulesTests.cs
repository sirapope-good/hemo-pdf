using Hemo.Pdf.Application.Hprp;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;
using Microsoft.Extensions.Options;

namespace Hemo.Pdf.Core.Tests;

/// <summary>Phase 4.5 (M1): save-guard rules + defensive column merge.</summary>
public class HprpSaveGuardRulesTests
{
    private static HprpTableColumnDef Col(string id) => new() { Id = id, Title = id, Weight = 1 };

    private static HprpLayout TableLayout(
        IReadOnlyList<HprpTableColumnDef>? inline = null,
        IReadOnlyList<HprpTableColumnDef>? overrides = null,
        IReadOnlyList<HprpTableBinding>? bindings = null,
        string? presetId = null) => new()
    {
        Elements =
        [
            new HprpDesignerElement
            {
                Id = "annual",
                Type = HprpDesignerElementTypes.ConfigTable,
                PresetId = presetId,
                TablePreset = inline is null ? null : new HprpTablePreset { Id = "inline", Columns = inline },
                ColumnOverrides = overrides,
                Bindings = bindings ?? [],
            },
        ],
    };

    [Fact]
    public void DuplicateColumnKey_InInlinePreset_IsReported_WithElementAndColumn()
    {
        var issues = HprpLayoutRules.Check(TableLayout(inline: [Col("hb"), Col("hct"), Col("HB")]));
        var issue = Assert.Single(issues);
        Assert.Equal(HprpLayoutIssueCodes.DuplicateColumn, issue.Code);
        Assert.Equal("annual", issue.ElementId);
        Assert.Equal("hb", issue.Column, ignoreCase: true);
        Assert.Contains("ซ้ำ", issue.MessageTh);
    }

    [Fact]
    public void DuplicateColumnKey_InOverrides_IsReported()
    {
        var issues = HprpLayoutRules.Check(TableLayout(inline: [Col("a")], overrides: [Col("x"), Col("x")]));
        Assert.Contains(issues, i => i.Code == HprpLayoutIssueCodes.DuplicateColumn && i.Column == "x");
    }

    [Fact]
    public void Binding_ToMissingColumn_IsReported_DatePartsAndOtherContextsAreNot()
    {
        var issues = HprpLayoutRules.Check(TableLayout(
            inline: [Col("hb")],
            bindings:
            [
                new HprpTableBinding { Path = "months[].entries[].hb", Column = "hb" },
                new HprpTableBinding { Path = "months[].entries[].dayLabel", Column = "day" },
                new HprpTableBinding { Path = "months[].monthLabel", Column = "month", Context = HprpTableBindingContexts.GroupLabel },
                new HprpTableBinding { Path = "months[].entries[].labIsHistorical", Column = "lab", Context = HprpTableBindingContexts.LabHistorical },
                new HprpTableBinding { Path = "months[].entries[].nurse", Column = "nurse" },
            ]));
        var issue = Assert.Single(issues);
        Assert.Equal(HprpLayoutIssueCodes.BindingMissingColumn, issue.Code);
        Assert.Equal("nurse", issue.Column);
    }

    [Fact]
    public void PresetColumns_AreResolvedThroughLookup()
    {
        var preset = new HprpTablePreset { Id = "p1", Columns = [Col("hb")] };
        var layout = TableLayout(presetId: "p1", bindings: [new HprpTableBinding { Path = "x", Column = "hct" }]);
        Assert.Single(HprpLayoutRules.Check(layout, id => id == "p1" ? preset : null));
        // Unknown preset: no binding check (reference validator reports the missing preset).
        Assert.Empty(HprpLayoutRules.Check(layout, _ => null));
    }

    [Fact]
    public void MergeColumns_DuplicateBaseIds_DoesNotThrow_FirstWins()
    {
        var merged = HprpTablePresetResolver.MergeColumns(
            [Col("hb"), new HprpTableColumnDef { Id = "hb", Title = "second" }, Col("hct")],
            [new HprpTableColumnDef { Id = "remarks", Title = "R" }]);
        Assert.Equal(["hb", "hct", "remarks"], merged.Select(c => c.Id));
        Assert.Equal("hb", merged[0].Title);
    }

    [Fact]
    public void AllShippedDesignerTemplates_PassTheRules()
    {
        var templatesRoot = HprpTestAssets.TemplatesRoot();
        var presets = new HprpTablePresetStore(Options.Create(new HprpTemplateOptions
        {
            RootPath = templatesRoot,
            PackagesRootPath = Path.Combine(templatesRoot, "_no-packages"),
        }));
        var checkedCount = 0;
        foreach (var dir in Directory.EnumerateDirectories(Path.Combine(templatesRoot, "reports"), "*", SearchOption.AllDirectories))
        {
            if (!File.Exists(Path.Combine(dir, "manifest.json")) || !File.Exists(Path.Combine(dir, "layout.json")))
                continue;
            var package = HprpPackageReader.ReadDirectory(dir);
            if (!HprpLayoutModes.IsDesigner(package.Manifest))
                continue;
            checkedCount++;
            var issues = HprpLayoutRules.Check(package.Layout, id => presets.TryGet(id));
            Assert.True(issues.Count == 0, dir + ": " + string.Join("; ", issues.Select(i => i.Message)));
        }

        Assert.True(checkedCount >= 5, "designer templates checked: " + checkedCount);
    }

    [Fact]
    public void RenderFailure_NamesTheElement()
    {
        var ex = new InvalidOperationException("outer",
            new HprpElementRenderException("annual", "config-table", new ArgumentException("An item with the same key has already been added. Key: hb")));
        var issue = HprpSaveGuard.FromException(ex);
        Assert.Equal(HprpLayoutIssueCodes.RenderFailed, issue.Code);
        Assert.Equal("annual", issue.ElementId);
        Assert.Contains("Key: hb", issue.Message);
        Assert.Contains("annual", issue.MessageTh);
    }
}
