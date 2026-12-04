namespace Hemo.Pdf.Core.Rendering;

/// <summary>
/// Phase 6 (canvas vs PDF overlay): ambient request to rasterise the render instead of writing a
/// PDF. A caller opens a scope with <see cref="Begin"/>; <c>QuestPdfRenderer</c> fills
/// <see cref="Capture.Pages"/> with PNG pages at <see cref="Capture.Dpi"/>. Outside a scope
/// rendering is unchanged. Renderers that do not go through QuestPDF leave <c>Pages</c> null.
/// </summary>
public static class PageImageCapture
{
    public const int MinDpi = 36;
    public const int MaxDpi = 200;

    private static readonly AsyncLocal<Capture?> Ambient = new();

    public static Capture Begin(int dpi)
    {
        var capture = new Capture(Ambient.Value, Math.Clamp(dpi, MinDpi, MaxDpi));
        Ambient.Value = capture;
        return capture;
    }

    /// <summary>The active capture, if any (flows into <c>Task.Run</c>).</summary>
    public static Capture? Current => Ambient.Value;

    public sealed class Capture : IDisposable
    {
        private readonly Capture? _previous;
        private bool _disposed;

        internal Capture(Capture? previous, int dpi)
        {
            _previous = previous;
            Dpi = dpi;
        }

        public int Dpi { get; }

        /// <summary>PNG bytes per page, set by the renderer.</summary>
        public IReadOnlyList<byte[]>? Pages { get; set; }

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
