namespace Hemo.Pdf.Core.Hprp;

/// <summary>Slices bound data-grid rows using <see cref="HprpChrome.RowFrom"/> / <see cref="HprpChrome.RowCount"/>.</summary>
public static class HprpDataGridRows
{
    public static IReadOnlyList<IReadOnlyList<string>> Slice(
        IReadOnlyList<IReadOnlyList<string>> rows,
        HprpChrome? chrome)
    {
        if (rows is null || rows.Count == 0)
            return rows ?? [];

        var from = chrome?.RowFrom ?? 0;
        var take = chrome?.RowCount;
        if (from <= 0 && take is null)
            return rows;

        if (from < 0)
            from = 0;
        if (from >= rows.Count)
            return [];

        IEnumerable<IReadOnlyList<string>> slice = rows.Skip(from);
        if (take is >= 0)
            slice = slice.Take(take.Value);

        return slice.ToList();
    }
}
