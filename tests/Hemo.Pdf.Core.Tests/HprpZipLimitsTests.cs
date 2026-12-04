using System.IO.Compression;
using System.Text;
using Hemo.Pdf.Core.Hprp;

namespace Hemo.Pdf.Core.Tests;

/// <summary>Phase 4.5 (S10): .hprp zip limits.</summary>
public class HprpZipLimitsTests
{
    private const string Manifest = """{"id":"limits-demo","displayName":"Limits demo","engineVersion":1}""";
    private const string Layout = """{"elements":[]}""";

    private static MemoryStream Zip(Action<ZipArchive> extra)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "manifest.json", Encoding.UTF8.GetBytes(Manifest), CompressionLevel.Optimal);
            Write(zip, "layout.json", Encoding.UTF8.GetBytes(Layout), CompressionLevel.Optimal);
            extra(zip);
        }

        ms.Position = 0;
        return ms;
    }

    private static void Write(ZipArchive zip, string name, byte[] bytes, CompressionLevel level)
    {
        using var s = zip.CreateEntry(name, level).Open();
        s.Write(bytes);
    }

    private static byte[] Random(long size)
    {
        var bytes = new byte[size];
        new Random(42).NextBytes(bytes);
        return bytes;
    }

    [Fact]
    public void NormalPackage_Reads()
    {
        var package = HprpPackageReader.ReadZip(Zip(_ => { }));
        Assert.Equal("limits-demo", package.Manifest.Id);
    }

    [Fact]
    public void TooManyEntries_IsRejected()
    {
        var ex = Assert.Throws<HprpPackageLimitException>(() => HprpPackageReader.ReadZip(Zip(zip =>
        {
            for (var i = 0; i < HprpZipLimits.MaxEntries; i++)
                Write(zip, $"labels.x{i}.json", "{}"u8.ToArray(), CompressionLevel.Fastest);
        })));
        Assert.Contains("entries", ex.Message);
        Assert.Contains("เกินกำหนด", ex.MessageTh);
    }

    [Fact]
    public void OversizedEntry_IsRejected()
    {
        var ex = Assert.Throws<HprpPackageLimitException>(() => HprpPackageReader.ReadZip(Zip(zip =>
            Write(zip, "sample.json", Random(HprpZipLimits.MaxEntryUncompressedBytes + 1), CompressionLevel.NoCompression))));
        Assert.Contains("sample.json", ex.Message);
        Assert.Contains("per entry", ex.Message);
    }

    [Fact]
    public void HighCompressionRatio_IsRejected_AsZipBomb()
    {
        var ex = Assert.Throws<HprpPackageLimitException>(() => HprpPackageReader.ReadZip(Zip(zip =>
            Write(zip, "sample.json", new byte[4 * 1024 * 1024], CompressionLevel.Optimal))));
        Assert.Contains("zip bomb", ex.Message);
        Assert.Contains(" KB → 4 MB", ex.Message);
        Assert.Contains("บีบอัด", ex.MessageTh);
    }

    [Fact]
    public void TotalUncompressedSize_IsCapped()
    {
        var chunk = Random(7L * 1024 * 1024);
        var ex = Assert.Throws<HprpPackageLimitException>(() => HprpPackageReader.ReadZip(Zip(zip =>
        {
            for (var i = 0; i < 5; i++)
                Write(zip, $"library/tables/big-{i}.json", chunk, CompressionLevel.NoCompression);
        })));
        Assert.Contains("in total", ex.Message);
    }
}
