using System.Globalization;
using System.Text.RegularExpressions;

namespace Hemo.Pdf.Core.Hprp;

/// <summary>
/// Review fix 4: optional per-bind display format, set in the Studio inspector (<c>format</c> on a box-text,
/// box-text item, field-row segment or header line).
/// <list type="bullet">
/// <item><c>date:ce</c> / <c>date:be</c> — Gregorian (ค.ศ.) or Buddhist (พ.ศ., +543) year, default pattern <c>dd/MM/yyyy</c>.</item>
/// <item><c>date:ce:&lt;pattern&gt;</c> / <c>date:be:&lt;pattern&gt;</c> — .NET date pattern, e.g. <c>d MMMM yyyy</c>;
/// month and day names are Thai (<c>th-TH</c>). <c>date:ce-en:&lt;pattern&gt;</c> uses English names.</item>
/// </list>
/// The bound text is read as <c>dd/MM/yyyy</c> (optionally with <c>HH:mm</c>), ISO <c>yyyy-MM-dd</c> or an ISO
/// date-time. A year above 2400 is taken as already Buddhist. Text that is not a date, and an unknown format,
/// print unchanged — a format never blanks a value.
/// </summary>
public static class HprpBindFormat
{
    public const string DateCe = "date:ce";
    public const string DateBe = "date:be";
    public const string DefaultDatePattern = "dd/MM/yyyy";

    /// <summary>qe11 Phase 2: <c>time</c> / <c>time:HH:mm</c> — clock time as written (no zone conversion).</summary>
    public const string TimePrefix = "time";

    private static readonly string[] InputPatterns =
    [
        "dd/MM/yyyy", "d/M/yyyy", "dd/MM/yyyy HH:mm", "d/M/yyyy H:mm", "dd/MM/yyyy HH:mm:ss",
        "yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
    ];

    /// <summary>
    /// HEM-1074 Phase 3: declarative <c>prefix</c> / <c>suffix</c> around a resolved (already formatted) value.
    /// A blank value is returned unchanged, so an empty bind never prints a dangling " Kg" / " ml".
    /// </summary>
    public static string? Affix(string? value, string? prefix, string? suffix)
    {
        if (string.IsNullOrWhiteSpace(value) || (string.IsNullOrEmpty(prefix) && string.IsNullOrEmpty(suffix)))
            return value;
        return (prefix ?? "") + value + (suffix ?? "");
    }

    public static string? Apply(string? value, string? format)
    {
        if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(format))
            return value;

        var spec = format.Trim();
        if (IsTimeSpec(spec))
            return ApplyTime(value.Trim(), spec) ?? value;
        if (!spec.StartsWith("date:", StringComparison.OrdinalIgnoreCase))
            return value;

        var rest = spec[5..];
        var colon = rest.IndexOf(':');
        var era = (colon < 0 ? rest : rest[..colon]).Trim().ToLowerInvariant();
        var pattern = colon < 0 ? DefaultDatePattern : rest[(colon + 1)..];
        if (string.IsNullOrWhiteSpace(pattern))
            pattern = DefaultDatePattern;

        if (!TryParseDate(value.Trim(), out var date))
            return value;

        CultureInfo culture;
        switch (era)
        {
            case "be":
                culture = (CultureInfo)CultureInfo.GetCultureInfo("th-TH").Clone();
                culture.DateTimeFormat.Calendar = new ThaiBuddhistCalendar();
                break;
            case "ce":
                culture = (CultureInfo)CultureInfo.GetCultureInfo("th-TH").Clone();
                culture.DateTimeFormat.Calendar = new GregorianCalendar();
                break;
            case "ce-en":
                culture = CultureInfo.GetCultureInfo("en-GB");
                break;
            default:
                return value;
        }

        try
        {
            return date.ToString(pattern, culture);
        }
        catch (FormatException)
        {
            return value;
        }
    }

    private static bool IsTimeSpec(string spec) =>
        spec.Equals(TimePrefix, StringComparison.OrdinalIgnoreCase)
        || spec.StartsWith("time:", StringComparison.OrdinalIgnoreCase);

    private static string? ApplyTime(string text, string spec)
    {
        var pattern = spec.Length > 5 ? spec[5..].Trim() : "";
        if (pattern.Length == 0)
            pattern = "HH:mm";

        int h, m;
        var iso = Regex.Match(text, @"(?:^|T|\s)(\d{1,2}):(\d{2})(?::\d{2}(?:\.\d+)?)?\s*(Z|[+-]\d{2}:?\d{2})?$", RegexOptions.CultureInvariant);
        if (iso.Success)
        {
            h = int.Parse(iso.Groups[1].Value, CultureInfo.InvariantCulture);
            m = int.Parse(iso.Groups[2].Value, CultureInfo.InvariantCulture);
        }
        else
        {
            return null;
        }

        if (h > 23 || m > 59)
            return null;
        return pattern
            .Replace("HH", h.ToString("00", CultureInfo.InvariantCulture))
            .Replace("H", h.ToString(CultureInfo.InvariantCulture))
            .Replace("mm", m.ToString("00", CultureInfo.InvariantCulture));
    }

    public static bool TryParseDate(string text, out DateTime date)
    {
        if (DateTime.TryParseExact(text, InputPatterns, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
            || (text.Length >= 10 && text[4] == '-'
                && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto)
                && (date = dto.DateTime) != default))
        {
            if (date.Year > 2400)
                date = date.AddYears(-543);
            return true;
        }

        date = default;
        return false;
    }
}
