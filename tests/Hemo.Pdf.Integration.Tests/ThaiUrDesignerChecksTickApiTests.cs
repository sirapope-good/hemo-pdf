using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Hemo.Pdf.Integration.Tests;

/// <summary>
/// HEM-1074: footer check boxes of the clinical-03 designer variants tick exactly where the C# form ticks them.
/// A ticked box draws the check mark stroke in #367EB5 (PdfCheckbox.CheckedSvg); the marks are vector paths,
/// so the glyph parity test cannot see them (the thaiur-designer seed had 30 hyphenated [name=...-...] check
/// binds that never resolved, yet text parity passed). Compares every check-mark position (within 2 pt).
/// </summary>
public class ThaiUrDesignerChecksTickApiTests : IClassFixture<PdfApiWebApplicationFactory>
{
    private const string TemplateId = "clinical-03-hemodialysis-record";
    private static int _user;
    private readonly PdfApiWebApplicationFactory _factory;

    public ThaiUrDesignerChecksTickApiTests(PdfApiWebApplicationFactory factory) => _factory = factory;

    [Theory]
    [InlineData("thaiur", "thaiur")]
    [InlineData("thaiur", "hd-av")]
    [InlineData("thaiur", "long")]
    [InlineData("thaiur", "no-ac")]
    [InlineData("thaiur", "empty-hd")]
    [InlineData("default", "hd-av")]
    [InlineData("default", "long")]
    [InlineData("default", "thaiur")]
    public async Task DesignerVariant_TicksSameCheckboxesAsCSharpForm(string csVariant, string fixture)
    {
        var data = JsonNode.Parse(File.ReadAllText(MockPath(fixture)))!;
        var cs = CheckMarks(await Preview(csVariant, data));
        var designer = CheckMarks(await Preview(csVariant + "-designer", data));

        Assert.True(cs.Count > 0, $"{csVariant}/{fixture}: the C# form ticks no checkbox, fixture cannot prove ticking");
        var missing = cs.Where(e => !designer.Any(a => Same(e, a))).ToList();
        var extra = designer.Where(a => !cs.Any(e => Same(e, a))).ToList();
        Assert.True(missing.Count == 0 && extra.Count == 0 && cs.Count == designer.Count,
            $"{csVariant}/{fixture}: C# ticks {cs.Count}, designer ticks {designer.Count}; " +
            $"missing in designer: [{string.Join("; ", missing.Select(Show))}]; extra in designer: [{string.Join("; ", extra.Select(Show))}]");
    }

    // Checkbox placement differs by up to ~1 pt between the C# form and the element layout (SVG scale);
    // a missing tick is a whole checkbox away, so 2 pt tells ticks apart without asserting placement.
    private const double TolerancePt = 2.0;

    private static bool Same((int Page, double X, double Y) a, (int Page, double X, double Y) b) =>
        a.Page == b.Page && Math.Abs(a.X - b.X) <= TolerancePt && Math.Abs(a.Y - b.Y) <= TolerancePt;

    private static string Show((int Page, double X, double Y) m) =>
        $"p{m.Page} {m.X.ToString("F1", CultureInfo.InvariantCulture)},{m.Y.ToString("F1", CultureInfo.InvariantCulture)}";

    private static readonly Regex Cm = new(@"q\s+([-\d.]+)\s+([-\d.]+)\s+([-\d.]+)\s+([-\d.]+)\s+([-\d.]+)\s+([-\d.]+)\s+cm", RegexOptions.CultureInvariant);
    private const double PageScale = 0.25;
    private const string CheckColor = ".2118 .4941 .7098 RG";

    /// <summary>Positions (pt, top-left origin) of the check-mark strokes, from the page content streams.</summary>
    private static List<(int Page, double X, double Y)> CheckMarks(byte[] pdf)
    {
        var marks = new List<(int, double, double)>();
        var page = 0;
        foreach (var content in ContentStreams(pdf))
        {
            page++;
            var matches = Cm.Matches(content);
            for (var i = 0; i < matches.Count; i++)
            {
                var end = i + 1 < matches.Count ? matches[i + 1].Index : content.Length;
                var block = content.Substring(matches[i].Index, end - matches[i].Index);
                if (!block.Contains(CheckColor, StringComparison.Ordinal))
                    continue;
                var g = matches[i].Groups;
                double N(int k) => double.Parse(g[k].Value, CultureInfo.InvariantCulture);
                // Only axis-aligned placements (a 0 0 d e f) are used for checkboxes.
                // e / f are in the page space set by the outer ".25 0 0 -.25 0 842 cm" (quarter points),
                // independent of the checkbox size (the inner cm scale); store points.
                marks.Add((page, N(5) * PageScale, N(6) * PageScale));
            }
        }

        return marks;
    }

    /// <summary>Inflated page content streams, in page order (each page's /Contents arrays concatenated).</summary>
    private static List<string> ContentStreams(byte[] pdf)
    {
        var latin = Encoding.Latin1.GetString(pdf);
        var objects = new Dictionary<int, (string Dict, byte[] Stream)>();
        foreach (Match m in Regex.Matches(latin, @"(\d+)\s+(\d+)\s+obj(.*?)endobj", RegexOptions.Singleline))
        {
            var body = m.Groups[3].Value;
            var s = body.IndexOf("stream", StringComparison.Ordinal);
            if (s < 0)
            {
                objects[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)] = (body, []);
                continue;
            }

            var dict = body[..s];
            var start = s + "stream".Length;
            if (body[start] == (char)13) start++;
            if (body[start] == (char)10) start++;
            var end = body.LastIndexOf("endstream", StringComparison.Ordinal);
            var raw = pdf.AsSpan(m.Groups[3].Index + start, Math.Max(0, end - start)).ToArray();
            if (dict.Contains("/FlateDecode", StringComparison.Ordinal))
            {
                using var z = new ZLibStream(new MemoryStream(raw), CompressionMode.Decompress);
                using var ms = new MemoryStream();
                z.CopyTo(ms);
                raw = ms.ToArray();
            }

            objects[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)] = (dict, raw);
        }

        // Page order: walk /Pages kids.
        var pages = objects.Values.First(o => Regex.IsMatch(o.Dict, @"/Type\s*/Pages\b"));
        var kids = Regex.Match(pages.Dict, @"/Kids\s*\[(.*?)\]", RegexOptions.Singleline).Groups[1].Value;
        var result = new List<string>();
        foreach (Match k in Regex.Matches(kids, @"(\d+)\s+\d+\s+R"))
        {
            var pageDict = objects[int.Parse(k.Groups[1].Value, CultureInfo.InvariantCulture)].Dict;
            var contents = Regex.Match(pageDict, @"/Contents\s*(\[(.*?)\]|(\d+)\s+\d+\s+R)", RegexOptions.Singleline);
            var refs = contents.Groups[2].Success && contents.Groups[1].Value.StartsWith('[')
                ? contents.Groups[2].Value
                : contents.Groups[3].Value + " 0 R";
            var sb = new StringBuilder();
            foreach (Match r in Regex.Matches(refs, @"(\d+)\s+\d+\s+R"))
                sb.Append(Encoding.Latin1.GetString(objects[int.Parse(r.Groups[1].Value, CultureInfo.InvariantCulture)].Stream)).Append((char)10);
            result.Add(sb.ToString());
        }

        return result;
    }

    private async Task<byte[]> Preview(string variant, JsonNode data)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", $"dev:c03checks{Interlocked.Increment(ref _user)}");
        client.DefaultRequestHeaders.Add("X-Tenant-Code", "tenant-demo-a");
        var body = new JsonObject { ["templateId"] = TemplateId, ["variant"] = variant, ["data"] = data.DeepClone() };
        var response = await client.PostAsync("/api/hprp/preview", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"));
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{variant}: {response.StatusCode} {Encoding.UTF8.GetString(bytes)}");
        return bytes;
    }

    private static string MockPath(string fixture)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var file = Path.Combine(dir.FullName, "assets", "mock-data", $"template-04-hemosheet-{fixture}.json");
            if (File.Exists(file))
                return file;
            dir = dir.Parent;
        }

        throw new FileNotFoundException("mock fixture not found: " + fixture);
    }
}
