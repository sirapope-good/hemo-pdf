using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hemo.Pdf.Core.Formatting;

/// <summary>
/// Thai has no spaces between words and QuestPDF only wraps at whitespace /
/// zero-width spaces, so long Thai text broke mid-word ("อา/การ").
/// This inserts U+200B at ICU word boundaries inside Thai runs before rendering.
/// ICU is the system library (.NET already depends on it on Linux; <c>icu.dll</c>
/// on Windows 10+), so nothing is bundled. When ICU cannot be loaded the text is
/// returned unchanged. U+200B is invisible in Sarabun and pdftotext drops it.
/// </summary>
public static class ThaiLineBreaks
{
    public const char ZeroWidthSpace = '\u200B';

    private static readonly Lazy<IcuBreaker?> Breaker = new(IcuBreaker.TryCreate, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>True when ICU word segmentation is available on this host.</summary>
    public static bool IsAvailable => Breaker.Value is not null;

    public static bool ContainsThai(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        foreach (var ch in text)
        {
            if (IsThai(ch))
                return true;
        }

        return false;
    }

    /// <summary>Insert zero-width spaces between Thai words. Non-Thai text is untouched.</summary>
    public static string Segment(string text)
    {
        if (!ContainsThai(text) || text.Contains(ZeroWidthSpace, StringComparison.Ordinal))
            return text;

        var breaker = Breaker.Value;
        if (breaker is null)
            return text;

        var sb = new StringBuilder(text.Length + 16);
        var i = 0;
        while (i < text.Length)
        {
            if (!IsThai(text[i]))
            {
                sb.Append(text[i]);
                i++;
                continue;
            }

            var start = i;
            while (i < text.Length && IsThai(text[i]))
                i++;

            var run = text[start..i];
            var bounds = run.Length < 4 ? null : breaker.Boundaries(run);
            if (bounds is null)
            {
                sb.Append(run);
                continue;
            }

            var last = 0;
            foreach (var b in bounds)
            {
                if (b <= last || b >= run.Length)
                    continue;
                sb.Append(run, last, b - last).Append(ZeroWidthSpace);
                last = b;
            }

            sb.Append(run, last, run.Length - last);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Segment every Thai string value in request data. Keys that look like ids,
    /// dates, times, codes or base64 payloads are left alone.
    /// </summary>
    public static JsonElement? SegmentJson(JsonElement? data)
    {
        if (data is not { } element || !IsAvailable)
            return data;
        if (element.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.String))
            return data;

        var raw = element.GetRawText();
        if (!ContainsThai(raw) && !raw.Contains("\\u0E", StringComparison.OrdinalIgnoreCase))
            return data;

        var node = JsonNode.Parse(raw);
        var changed = false;
        node = Walk(node, key: null, ref changed);
        if (!changed)
            return data;

        using var doc = JsonDocument.Parse(node?.ToJsonString() ?? "null");
        return doc.RootElement.Clone();
    }

    private static JsonNode? Walk(JsonNode? node, string? key, ref bool changed)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var name in obj.Select(p => p.Key).ToList())
                {
                    var child = obj[name];
                    var updated = Walk(child, name, ref changed);
                    if (!ReferenceEquals(updated, child))
                        obj[name] = updated;
                }

                return obj;
            case JsonArray arr:
                for (var i = 0; i < arr.Count; i++)
                {
                    var child = arr[i];
                    var updated = Walk(child, key, ref changed);
                    if (!ReferenceEquals(updated, child))
                        arr[i] = updated;
                }

                return arr;
            case JsonValue value when value.TryGetValue<string>(out var s):
                if (SkipKey(key) || !ContainsThai(s))
                    return node;
                var seg = Segment(s);
                if (ReferenceEquals(seg, s) || seg == s)
                    return node;
                changed = true;
                return JsonValue.Create(seg);
            default:
                return node;
        }
    }

    private static bool SkipKey(string? key)
    {
        if (string.IsNullOrEmpty(key))
            return false;
        var k = key.ToLowerInvariant();
        return k.EndsWith("id", StringComparison.Ordinal)
            || k.Contains("date", StringComparison.Ordinal)
            || k.Contains("time", StringComparison.Ordinal)
            || k.Contains("base64", StringComparison.Ordinal)
            || k.Contains("code", StringComparison.Ordinal)
            || k.Contains("key", StringComparison.Ordinal)
            || k.Contains("month", StringComparison.Ordinal);
    }

    // Thai letters, vowels, tone marks and digits; excludes U+0E3F (baht) and U+0E5A/5B.
    private static bool IsThai(char ch) => ch is >= '\u0E01' and <= '\u0E3A' or >= '\u0E40' and <= '\u0E4E';

    private sealed class IcuBreaker
    {
        private const int UBRK_WORD = 1;
        private const int UBRK_DONE = -1;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr OpenFn(int type, [MarshalAs(UnmanagedType.LPStr)] string locale, [MarshalAs(UnmanagedType.LPWStr)] string text, int length, ref int status);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int StepFn(IntPtr breaker);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void CloseFn(IntPtr breaker);

        private readonly OpenFn _open;
        private readonly StepFn _first;
        private readonly StepFn _next;
        private readonly CloseFn _close;

        private IcuBreaker(OpenFn open, StepFn first, StepFn next, CloseFn close)
        {
            _open = open;
            _first = first;
            _next = next;
            _close = close;
        }

        public List<int>? Boundaries(string run)
        {
            var status = 0;
            var bi = _open(UBRK_WORD, "th", run, run.Length, ref status);
            if (bi == IntPtr.Zero || status > 0)
                return null;
            try
            {
                var list = new List<int>();
                _first(bi);
                for (var b = _next(bi); b != UBRK_DONE; b = _next(bi))
                    list.Add(b);
                return list;
            }
            finally
            {
                _close(bi);
            }
        }

        public static IcuBreaker? TryCreate()
        {
            if (string.Equals(Environment.GetEnvironmentVariable("HEMO_PDF_THAI_SEGMENT"), "off", StringComparison.OrdinalIgnoreCase))
                return null;

            try
            {
                foreach (var name in CandidateLibraries())
                {
                    if (!NativeLibrary.TryLoad(name, out var lib))
                        continue;
                    var suffix = FindSuffix(lib);
                    if (suffix is null)
                        continue;
                    var breaker = new IcuBreaker(
                        Marshal.GetDelegateForFunctionPointer<OpenFn>(NativeLibrary.GetExport(lib, "ubrk_open" + suffix)),
                        Marshal.GetDelegateForFunctionPointer<StepFn>(NativeLibrary.GetExport(lib, "ubrk_first" + suffix)),
                        Marshal.GetDelegateForFunctionPointer<StepFn>(NativeLibrary.GetExport(lib, "ubrk_next" + suffix)),
                        Marshal.GetDelegateForFunctionPointer<CloseFn>(NativeLibrary.GetExport(lib, "ubrk_close" + suffix)));
                    // Smoke test: a known Thai phrase must split.
                    var probe = breaker.Boundaries("ภาษาไทย");
                    if (probe is { Count: >= 2 })
                        return breaker;
                }
            }
            catch (Exception)
            {
                // ICU missing or incompatible: render without segmentation.
            }

            return null;
        }

        private static string? FindSuffix(IntPtr lib)
        {
            if (NativeLibrary.TryGetExport(lib, "ubrk_open", out _))
                return "";
            for (var v = 99; v >= 50; v--)
            {
                if (NativeLibrary.TryGetExport(lib, $"ubrk_open_{v}", out _))
                    return "_" + v;
            }

            return null;
        }

        private static IEnumerable<string> CandidateLibraries()
        {
            if (OperatingSystem.IsWindows())
            {
                yield return "icu.dll";
                yield return "icuuc.dll";
                yield break;
            }

            if (OperatingSystem.IsMacOS())
            {
                yield return "libicucore.dylib";
                yield break;
            }

            yield return "libicuuc.so";
            for (var v = 99; v >= 50; v--)
                yield return $"libicuuc.so.{v}";
        }
    }
}
