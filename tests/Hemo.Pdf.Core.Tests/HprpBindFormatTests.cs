using Hemo.Pdf.Core.Hprp;

namespace Hemo.Pdf.Core.Tests;

/// <summary>Review fix 4: optional per-bind date format (Gregorian / Buddhist year + pattern).</summary>
public class HprpBindFormatTests
{
    [Theory]
    [InlineData("15/03/1971", "date:be", "15/03/2514")]
    [InlineData("15/03/1971", "date:ce", "15/03/1971")]
    [InlineData("15/03/2514", "date:ce", "15/03/1971")]
    [InlineData("15/03/2514", "date:be", "15/03/2514")]
    [InlineData("1971-03-15", "date:be", "15/03/2514")]
    [InlineData("2026-12-10T08:30:00+07:00", "date:be:dd/MM/yyyy HH:mm", "10/12/2569 08:30")]
    [InlineData("04/09/2026 10:30", "date:ce:d/M/yy H:mm", "4/9/26 10:30")]
    [InlineData("15/03/1971", "date:be:d MMMM yyyy", "15 มีนาคม 2514")]
    [InlineData("15/03/1971", "date:be:d MMM yy", "15 มี.ค. 14")]
    [InlineData("15/03/1971", "date:ce:d MMMM yyyy", "15 มีนาคม 1971")]
    [InlineData("15/03/1971", "date:ce-en:d MMMM yyyy", "15 March 1971")]
    public void Dates(string value, string format, string expected) =>
        Assert.Equal(expected, HprpBindFormat.Apply(value, format));

    [Theory]
    [InlineData("ไม่ทราบ", "date:be")]
    [InlineData("15/03/1971", "number:0.00")]
    [InlineData("15/03/1971", "date:xx")]
    [InlineData("15/03/1971", null)]
    [InlineData("", "date:be")]
    public void NotADateOrUnknownFormat_PrintsUnchanged(string? value, string? format) =>
        Assert.Equal(value, HprpBindFormat.Apply(value, format));
}
