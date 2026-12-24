using System.Globalization;
using System.IO.Compression;

namespace Hemo.Pdf.Core.Hprp;

/// <summary>A .hprp that breaks the zip limits (entry count, sizes, compression ratio).</summary>
public sealed class HprpPackageLimitException : InvalidOperationException
{
    public HprpPackageLimitException(string message, string messageTh)
        : base(message)
    {
        MessageTh = messageTh;
    }

    public string MessageTh { get; }
}

/// <summary>
/// Phase 4.5 (S10): limits applied before any .hprp entry is read, so an upload cannot expand into a huge
/// amount of memory (zip bomb) or hold thousands of entries. Real packages are well below these: a full
/// clinical template with embedded library and sample is a few hundred KB uncompressed.
/// </summary>
public static class HprpZipLimits
{
    public const int MaxEntries = 500;
    public const long MaxEntryUncompressedBytes = 8L * 1024 * 1024;
    public const long MaxTotalUncompressedBytes = 32L * 1024 * 1024;
    public const double MaxCompressionRatio = 100;

    /// <summary>Entries smaller than this skip the ratio check (tiny repetitive JSON can compress very well).</summary>
    public const long RatioCheckFloorBytes = 1L * 1024 * 1024;

    public static void Check(IReadOnlyCollection<ZipArchiveEntry> entries)
    {
        if (entries.Count > MaxEntries)
        {
            throw new HprpPackageLimitException(
                $"The .hprp has {entries.Count} entries (max {MaxEntries}).",
                $"ไฟล์ .hprp มี {entries.Count} รายการข้างใน เกินกำหนด {MaxEntries} รายการ");
        }

        long total = 0;
        foreach (var entry in entries)
        {
            if (entry.Length > MaxEntryUncompressedBytes)
            {
                throw new HprpPackageLimitException(
                    $"Entry '{entry.FullName}' expands to {Mb(entry.Length)} (max {Mb(MaxEntryUncompressedBytes)} per entry).",
                    $"ไฟล์ '{entry.FullName}' ใน .hprp ขยายแล้วใหญ่ {Mb(entry.Length)} เกินกำหนด {Mb(MaxEntryUncompressedBytes)} ต่อไฟล์");
            }

            if (entry.Length >= RatioCheckFloorBytes
                && (entry.CompressedLength <= 0 || (double)entry.Length / entry.CompressedLength > MaxCompressionRatio))
            {
                throw new HprpPackageLimitException(
                    $"Entry '{entry.FullName}' is compressed more than {MaxCompressionRatio:0}:1 ({Mb(entry.CompressedLength)} → {Mb(entry.Length)}); refusing a possible zip bomb.",
                    $"ไฟล์ '{entry.FullName}' ใน .hprp ถูกบีบอัดมากผิดปกติ (เกิน {MaxCompressionRatio:0} เท่า) จึงไม่นำเข้า");
            }

            total += entry.Length;
            if (total > MaxTotalUncompressedBytes)
            {
                throw new HprpPackageLimitException(
                    $"The .hprp expands to more than {Mb(MaxTotalUncompressedBytes)} in total.",
                    $"ไฟล์ .hprp ขยายแล้วรวมเกิน {Mb(MaxTotalUncompressedBytes)}");
            }
        }
    }

    /// <summary>Opens an entry that may not inflate past its declared size (headers can lie).</summary>
    public static Stream OpenLimited(ZipArchiveEntry entry) =>
        new LimitedReadStream(entry.Open(), Math.Min(entry.Length, MaxEntryUncompressedBytes), entry.FullName);

    private static string Mb(long bytes) =>
        bytes < 1024 * 1024
            ? (bytes / 1024d).ToString("0.#", CultureInfo.InvariantCulture) + " KB"
            : (bytes / 1024d / 1024d).ToString("0.#", CultureInfo.InvariantCulture) + " MB";

    private sealed class LimitedReadStream(Stream inner, long limit, string name) : Stream
    {
        private long _read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override int Read(Span<byte> buffer) => Count(inner.Read(buffer));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int Count(int n)
        {
            _read += n;
            if (_read > limit)
            {
                throw new HprpPackageLimitException(
                    $"Entry '{name}' inflates past its declared size.",
                    $"ไฟล์ '{name}' ใน .hprp ขยายเกินขนาดที่ระบุไว้ จึงไม่นำเข้า");
            }

            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
