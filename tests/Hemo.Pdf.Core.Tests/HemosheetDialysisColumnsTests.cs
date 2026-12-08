using Hemo.Pdf.Core.Models.Hemosheet;
using Hemo.Pdf.Sections.Hemosheet;

namespace Hemo.Pdf.Core.Tests;

public class HemosheetDialysisColumnsTests
{
    [Fact]
    public void ShowHdf_True_WhenFeatureFlagSet()
    {
        var vm = new HemosheetReportViewModel
        {
            DialysisPrescription = new HemosheetPrescriptionViewModel { Mode = "HD" },
            LayoutContext = new HemosheetLayoutContextViewModel
            {
                Features = new Dictionary<string, bool> { ["showHdfColumns"] = true },
            },
        };

        Assert.True(HemosheetDialysisColumns.ShowHdf(vm));
    }

    [Fact]
    public void ShowHdf_True_WhenPrescriptionModeHdf()
    {
        var vm = new HemosheetReportViewModel
        {
            DialysisPrescription = new HemosheetPrescriptionViewModel { Mode = "HDF" },
            LayoutContext = new HemosheetLayoutContextViewModel
            {
                Features = new Dictionary<string, bool>(),
            },
        };

        Assert.True(HemosheetDialysisColumns.ShowHdf(vm));
    }

    [Fact]
    public void CellValues_InsertsSubstituteTotalAndRate_BetweenVpAndTmp()
    {
        var cells = HemosheetDialysisColumns.CellValues(
            new HemosheetDialysisRecordViewModel
            {
                Timestamp = new DateTime(2026, 8, 6, 10, 35, 0, DateTimeKind.Utc),
                Bps = 142,
                Bpd = 75,
                Hr = 80,
                Bfr = 300,
                Ap = -180,
                Vp = 120,
                HdfVolume = 4,
                HdfRate = 11.5f,
                Tmp = 80,
                Dc = 14,
                UfRate = 0.5f,
                UfTotal = 0.2f,
            },
            showHdf: true);

        Assert.Equal(HemosheetDialysisColumns.DataColumnCount(true), cells.Length);
        // After VP (index 6): total, rate, then TMP
        Assert.Equal("4", cells[7]);
        Assert.Equal("11.5", cells[8]);
        Assert.False(string.IsNullOrEmpty(cells[9])); // TMP
    }

    [Fact]
    public void FluidBoxes_AddTotalSubUnderSubstituteColumns_WhenHdf()
    {
        var vm = new HemosheetReportViewModel();
        var hd = HemosheetDialysisColumns.FluidBoxes(vm, showHdf: false);
        var hdf = HemosheetDialysisColumns.FluidBoxes(vm, showHdf: true);

        Assert.Equal(12, hd.Sum(b => b.Span));
        Assert.Equal(14, hdf.Sum(b => b.Span));
        Assert.DoesNotContain(hd, b => b.Label == "Total Sub.");
        // Legacy ThaiUR: "Total Sub." sits under the two Substitute columns (data columns 7–8).
        var before = hdf.TakeWhile(b => b.Label != "Total Sub.").Sum(b => b.Span);
        Assert.Equal(HemosheetDialysisColumns.SubstituteInsertAfterIndex + 1, before);
        Assert.Equal(2, hdf.Single(b => b.Label == "Total Sub.").Span);
    }

    [Fact]
    public void FluidBoxes_TotalUf_IsMaxRowTotalInMl_LikeLegacy()
    {
        var vm = new HemosheetReportViewModel
        {
            Dehydration = new HemosheetDehydrationViewModel { TotalUf = 2.5f },
            DialysisRecords =
            [
                new HemosheetDialysisRecordViewModel { UfTotal = 0f, HdfVolume = 2.98f },
                new HemosheetDialysisRecordViewModel { UfTotal = 3.9f, HdfVolume = 35.5f },
                new HemosheetDialysisRecordViewModel { UfTotal = 1.2f },
            ],
        };

        var hdf = HemosheetDialysisColumns.FluidBoxes(vm, showHdf: true);

        Assert.Equal("3900 ml", hdf.Single(b => b.Label == "Total UF").Value);
        Assert.Equal("35.5 L", hdf.Single(b => b.Label == "Total Sub.").Value);
    }

    [Fact]
    public void FluidBoxes_TotalUf_FallsBackToPrescription_WhenNoRows()
    {
        var vm = new HemosheetReportViewModel
        {
            Dehydration = new HemosheetDehydrationViewModel { TotalUf = 2.5f },
        };

        var hd = HemosheetDialysisColumns.FluidBoxes(vm, showHdf: false);

        Assert.Equal("2500 ml", hd.Single(b => b.Label == "Total UF").Value);
    }

    [Theory]
    [InlineData(false, 12)]
    [InlineData(true, 12)]
    [InlineData(true, 14)]
    public void ResolveHeaderLabels_KeepsEngineColumns_AndRenamesFromFile(bool showHdf, int fileCount)
    {
        var file = new List<string> { "เวลา", "BP", "MAP", "Pulse", "EBFR", "AP", "VP" };
        if (fileCount == 14)
            file.AddRange(["Substitute total", "Substitute rate"]);
        file.AddRange(["TMP", "Cond.", "UFR", "Total UF", "หมายเหตุ"]);

        var (heads, note) = HemosheetDialysisColumns.ResolveHeaderLabels(file, showHdf);

        Assert.Equal(HemosheetDialysisColumns.BaseColumnDefs.Length, heads.Length);
        Assert.Equal("เวลา", heads[0]);
        Assert.Equal("Total UF", heads[^1]);
        Assert.DoesNotContain(heads, h => h.StartsWith("Substitute", StringComparison.Ordinal));
        Assert.Equal("หมายเหตุ", note);
    }

    [Fact]
    public void ResolveHeaderLabels_UsesEngineDefaults_WhenNoFileHeaders()
    {
        var (heads, note) = HemosheetDialysisColumns.ResolveHeaderLabels(null, showHdf: true);

        Assert.Equal(HemosheetDialysisColumns.BaseColumnDefs.Select(d => d.Head), heads);
        Assert.Equal("Note", note);
    }
}
