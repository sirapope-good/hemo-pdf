using System.Buffers.Binary;

namespace Hemo.Pdf.Rendering;

/// <summary>
/// Approximate Sarabun text width / wrapped line count from the TTF advance widths
/// (cmap + hmtx; no kerning or shaping — Thai marks have zero advance in Sarabun).
/// Used only to *report* clamped cells (Phase 4.6 S7): layout safety never depends on it.
/// </summary>
public static class TextWidthEstimator
{
    private static readonly Lazy<Metrics?> Regular = new(() => Metrics.TryLoad("Sarabun-Regular.ttf"));
    private static readonly Lazy<Metrics?> Bold = new(() => Metrics.TryLoad("Sarabun-SemiBold.ttf") ?? Metrics.TryLoad("Sarabun-Bold.ttf"));

    /// <summary>
    /// Greedy wrap like QuestPDF: break at spaces / zero-width spaces / newlines,
    /// split a word that is wider than the line by character.
    /// </summary>
    public static int EstimateLines(string? text, float widthPt, float fontSizePt, bool bold = false)
    {
        if (string.IsNullOrEmpty(text))
            return 1;
        if (widthPt <= 0.5f)
            return int.MaxValue;

        var m = (bold ? Bold.Value : null) ?? Regular.Value;
        float Adv(int cp) => (m?.Advance(cp) ?? 0.52f) * fontSizePt;
        var spaceW = Adv(' ');

        var total = 0;
        foreach (var paragraph in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var lines = 1;
            float lineW = 0;
            foreach (var word in paragraph.Split(new[] { ' ', '\u200B' }))
            {
                float wordW = 0;
                foreach (var r in word.EnumerateRunes())
                    wordW += Adv(r.Value);
                var gap = lineW > 0 ? spaceW : 0;
                if (lineW + gap + wordW <= widthPt + 0.01f)
                {
                    lineW += gap + wordW;
                    continue;
                }

                if (wordW <= widthPt + 0.01f)
                {
                    if (lineW > 0)
                        lines++;
                    lineW = wordW;
                    continue;
                }

                // Word wider than the line: QuestPDF breaks it by character.
                if (lineW > 0)
                    lines++;
                lineW = 0;
                foreach (var r in word.EnumerateRunes())
                {
                    var a = Adv(r.Value);
                    if (lineW + a > widthPt + 0.01f && lineW > 0)
                    {
                        lines++;
                        lineW = 0;
                    }

                    lineW += a;
                }
            }

            total += lines;
        }

        return total;
    }

    private sealed class Metrics
    {
        private readonly Dictionary<int, ushort> _glyphs;
        private readonly ushort[] _advances;
        private readonly float _unitsPerEm;

        private Metrics(Dictionary<int, ushort> glyphs, ushort[] advances, float unitsPerEm)
        {
            _glyphs = glyphs;
            _advances = advances;
            _unitsPerEm = unitsPerEm;
        }

        /// <summary>Advance in em.</summary>
        public float Advance(int codePoint)
        {
            if (codePoint is 0x200B or 0x200C or 0x200D or 0xFEFF)
                return 0;
            if (_glyphs.TryGetValue(codePoint, out var gid))
                return _advances[Math.Min(gid, _advances.Length - 1)] / _unitsPerEm;
            return 0.55f;
        }

        public static Metrics? TryLoad(string fileName)
        {
            try
            {
                var dir = FontRegistration.FontsDirectory;
                if (dir is null)
                    return null;
                var path = Directory.EnumerateFiles(dir, fileName, SearchOption.AllDirectories).FirstOrDefault();
                return path is null ? null : Parse(File.ReadAllBytes(path));
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static Metrics? Parse(byte[] font)
        {
            var span = font.AsSpan();
            int numTables = BinaryPrimitives.ReadUInt16BigEndian(span[4..]);
            var tables = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < numTables; i++)
            {
                var rec = span.Slice(12 + i * 16, 16);
                var tag = System.Text.Encoding.ASCII.GetString(rec[..4]);
                tables[tag] = (int)BinaryPrimitives.ReadUInt32BigEndian(rec[8..]);
            }

            if (!tables.TryGetValue("head", out var head) || !tables.TryGetValue("hhea", out var hhea)
                || !tables.TryGetValue("hmtx", out var hmtx) || !tables.TryGetValue("cmap", out var cmap)
                || !tables.TryGetValue("maxp", out var maxp))
                return null;

            float unitsPerEm = BinaryPrimitives.ReadUInt16BigEndian(span[(head + 18)..]);
            int numHMetrics = BinaryPrimitives.ReadUInt16BigEndian(span[(hhea + 34)..]);
            int numGlyphs = BinaryPrimitives.ReadUInt16BigEndian(span[(maxp + 4)..]);
            var advances = new ushort[Math.Max(1, numGlyphs)];
            ushort last = 0;
            for (var g = 0; g < advances.Length; g++)
            {
                if (g < numHMetrics)
                    last = BinaryPrimitives.ReadUInt16BigEndian(span[(hmtx + g * 4)..]);
                advances[g] = last;
            }

            var glyphs = new Dictionary<int, ushort>();
            int subtables = BinaryPrimitives.ReadUInt16BigEndian(span[(cmap + 2)..]);
            int best = -1, bestFormat = 0;
            for (var i = 0; i < subtables; i++)
            {
                var rec = cmap + 4 + i * 8;
                int platform = BinaryPrimitives.ReadUInt16BigEndian(span[rec..]);
                int encoding = BinaryPrimitives.ReadUInt16BigEndian(span[(rec + 2)..]);
                var offset = cmap + (int)BinaryPrimitives.ReadUInt32BigEndian(span[(rec + 4)..]);
                int format = BinaryPrimitives.ReadUInt16BigEndian(span[offset..]);
                var unicode = platform == 0 || (platform == 3 && encoding is 1 or 10);
                if (!unicode)
                    continue;
                if ((format == 12 && bestFormat != 12) || (format == 4 && best < 0))
                {
                    best = offset;
                    bestFormat = format;
                }
            }

            if (best < 0)
                return null;

            if (bestFormat == 12)
            {
                var groups = (int)BinaryPrimitives.ReadUInt32BigEndian(span[(best + 12)..]);
                for (var i = 0; i < groups; i++)
                {
                    var g = best + 16 + i * 12;
                    var start = (int)BinaryPrimitives.ReadUInt32BigEndian(span[g..]);
                    var end = (int)BinaryPrimitives.ReadUInt32BigEndian(span[(g + 4)..]);
                    var gid = (int)BinaryPrimitives.ReadUInt32BigEndian(span[(g + 8)..]);
                    for (var cp = start; cp <= end && cp - start < 0x10000; cp++)
                        glyphs[cp] = (ushort)(gid + cp - start);
                }
            }
            else
            {
                int segX2 = BinaryPrimitives.ReadUInt16BigEndian(span[(best + 6)..]);
                var ends = best + 14;
                var starts = ends + segX2 + 2;
                var deltas = starts + segX2;
                var rangeOffsets = deltas + segX2;
                for (var s = 0; s < segX2 / 2; s++)
                {
                    int end = BinaryPrimitives.ReadUInt16BigEndian(span[(ends + s * 2)..]);
                    int start = BinaryPrimitives.ReadUInt16BigEndian(span[(starts + s * 2)..]);
                    var delta = BinaryPrimitives.ReadInt16BigEndian(span[(deltas + s * 2)..]);
                    int ro = BinaryPrimitives.ReadUInt16BigEndian(span[(rangeOffsets + s * 2)..]);
                    for (var cp = start; cp <= end && cp != 0xFFFF; cp++)
                    {
                        int gid;
                        if (ro == 0)
                        {
                            gid = (cp + delta) & 0xFFFF;
                        }
                        else
                        {
                            var addr = rangeOffsets + s * 2 + ro + (cp - start) * 2;
                            gid = BinaryPrimitives.ReadUInt16BigEndian(span[addr..]);
                            if (gid != 0)
                                gid = (gid + delta) & 0xFFFF;
                        }

                        if (gid != 0)
                            glyphs[cp] = (ushort)gid;
                    }
                }
            }

            return new Metrics(glyphs, advances, unitsPerEm <= 0 ? 1000 : unitsPerEm);
        }
    }
}
