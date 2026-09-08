using System.Text.Json;
using Hemo.Pdf.Core.Hprp;
using Hemo.Pdf.Core.Hprp.Table;

namespace Hemo.Pdf.Core.Tests;

public class HprpDataGridRowsTests
{
    [Fact]
    public void Slice_NoChrome_ReturnsAll()
    {
        IReadOnlyList<IReadOnlyList<string>> rows = [["a"], ["b"], ["c"]];
        var sliced = HprpDataGridRows.Slice(rows, null);
        Assert.Equal(3, sliced.Count);
        Assert.Same(rows, sliced);
    }

    [Fact]
    public void Slice_RowFromAndCount()
    {
        IReadOnlyList<IReadOnlyList<string>> rows = [["a"], ["b"], ["c"], ["d"]];
        var sliced = HprpDataGridRows.Slice(rows, new HprpChrome { RowFrom = 1, RowCount = 2 });
        Assert.Equal(2, sliced.Count);
        Assert.Equal("b", sliced[0][0]);
        Assert.Equal("c", sliced[1][0]);
    }

    [Fact]
    public void BindDesignerDataGrid_AppliesRowWindow()
    {
        var element = new HprpDesignerElement
        {
            Type = HprpDesignerElementTypes.DataGrid,
            BindRows = "$.rows",
            ColumnHeadersBind = "$.columnHeaders",
            Chrome = new HprpChrome { RowFrom = 1, RowCount = 1 },
        };
        var data = JsonSerializer.SerializeToElement(new
        {
            columnHeaders = new[] { "A" },
            rows = new[] { new[] { "r0" }, new[] { "r1" }, new[] { "r2" } },
        });

        var grid = HprpBinder.BindDesignerDataGrid(element, data, new Dictionary<string, string>());
        Assert.NotNull(grid);
        Assert.Single(grid!.Rows);
        Assert.Equal("r1", grid.Rows[0][0]);
    }
}

public class HprpDesignerDataGridSplitTests
{
    [Fact]
    public void Fit_SplitsOverflowAndKeepsHeaderOnLeftover()
    {
        var element = new HprpDesignerElement
        {
            Id = "grid",
            Type = HprpDesignerElementTypes.DataGrid,
            BindRows = "$.rows",
            Box = new HprpDesignerBox { WMm = 281, HMm = 200 },
            Chrome = new HprpChrome { RowHeightMm = 6.5f, HeaderHeightMm = 8f },
        };

        var rows = Enumerable.Range(0, 20).Select(i => new[] { i.ToString() }).ToArray();
        var data = JsonSerializer.SerializeToElement(new { rows });

        var remain = 8f + 6.5f * 4 + 0.2f;
        var (fitted, leftover) = HprpDesignerDataGridSplit.Fit(element, data, remain);

        Assert.Equal(0, fitted.Chrome!.RowFrom);
        Assert.Equal(4, fitted.Chrome.RowCount);
        Assert.NotNull(leftover);
        Assert.Equal(4, leftover!.Chrome!.RowFrom);
        Assert.Equal(16, leftover.Chrome.RowCount);
        Assert.Equal(8f, leftover.Chrome.HeaderHeightMm);
    }
}
