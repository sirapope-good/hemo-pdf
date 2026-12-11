namespace Hemo.Pdf.Core.Rendering;

/// <summary>
/// One place where text did not fit and was clamped (or rows were hidden), a bind that is not in the
/// report data (<see cref="RenderWarnings.KindBindMissing"/>), or a data-grid width list that does not
/// match its columns (<see cref="RenderWarnings.KindColumnWidthsMismatch"/>).
/// </summary>
public sealed record RenderWarning(string Kind, string Element, string? Column, string? Row, string? Text);

/// <summary>Where a fitted text sits, for <see cref="RenderWarning"/> reporting.</summary>
public sealed record RenderSite(string Element, string? Column = null, string? Row = null);

/// <summary>
/// Ambient per-render collector. A caller (preview service) opens a scope with
/// <see cref="Begin"/>; composers report clamped cells with <see cref="Report"/>.
/// QuestPDF lays a document out more than once, so reports are de-duplicated by
/// kind + element + column + row. Outside a scope reporting is a no-op.
/// </summary>
public static class RenderWarnings
{
    public const string KindTextClamped = "text-clamped";
    public const string KindRowsHidden = "rows-hidden";

    /// <summary>Review fix 2: a bind path that is not in the data (prints blank). Text = the path.</summary>
    public const string KindBindMissing = "bind-missing";

    /// <summary>Review fix 2: <c>chrome.columnWidths</c> count differs from the data-grid column count.</summary>
    public const string KindColumnWidthsMismatch = "column-widths-mismatch";
    public const int MaxItems = 200;

    private static readonly AsyncLocal<Collector?> Ambient = new();

    public static Collector Begin()
    {
        var collector = new Collector(Ambient.Value);
        Ambient.Value = collector;
        return collector;
    }

    public static bool Active => Ambient.Value is not null;

    public static void Report(string kind, RenderSite site, string? text = null) =>
        Ambient.Value?.Add(new RenderWarning(kind, site.Element, site.Column, site.Row, Shorten(text)));

    private static string? Shorten(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        var clean = text.Replace("\u200B", "", StringComparison.Ordinal).ReplaceLineEndings(" ").Trim();
        return clean.Length <= 60 ? clean : clean[..57] + "...";
    }

    public sealed class Collector : IDisposable
    {
        private readonly Collector? _previous;
        private readonly object _gate = new();
        private readonly Dictionary<string, RenderWarning> _items = new(StringComparer.Ordinal);
        private readonly List<string> _order = new();
        private bool _disposed;

        internal Collector(Collector? previous) => _previous = previous;

        public IReadOnlyList<RenderWarning> Items
        {
            get
            {
                lock (_gate)
                    return _order.Select(k => _items[k]).ToList();
            }
        }

        internal void Add(RenderWarning warning)
        {
            var key = $"{warning.Kind}\u001f{warning.Element}\u001f{warning.Column}\u001f{warning.Row}";
            lock (_gate)
            {
                if (_items.ContainsKey(key) || _order.Count >= MaxItems)
                    return;
                _items[key] = warning;
                _order.Add(key);
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (ReferenceEquals(Ambient.Value, this))
                Ambient.Value = _previous;
        }
    }
}
