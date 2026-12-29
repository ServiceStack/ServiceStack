using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ServiceStack.Blazor;

/// <summary>
/// Formats values in schema grids, with dates in the user's timezone
/// </summary>
public static class SchemaFormats
{
    /// <summary>
    /// Format dates and the [Intl*] formats of a Data Model. Returns null for values that have another format
    /// </summary>
    public static string? Format(object value, FormatInfo? format, TimeZoneInfo timeZone, DateTime? utcNow = null)
    {
        var options = ParseOptions(format?.Options);
        if (ToLocalTime(value, timeZone) is { } date)
        {
            return format?.Method switch
            {
                null => FormatDate(date),
                "Intl.DateTimeFormat" => FormatDate(date, options),
                "Intl.RelativeTimeFormat" => FormatRelativeTime(date - TimeZoneInfo.ConvertTimeFromUtc(utcNow ?? DateTime.UtcNow, timeZone)),
                _ => null,
            };
        }
        return format?.Method == "Intl.NumberFormat" && value.GetType().IsNumericType()
            ? FormatNumber(Convert.ToDecimal(value, CultureInfo.InvariantCulture), options)
            : null;
    }

    /// <summary>
    /// The user's local time of dates that have a timezone, other dates are returned as they are
    /// </summary>
    public static DateTime? ToLocalTime(object value, TimeZoneInfo timeZone)
    {
        DateTimeOffset date;
        switch (value)
        {
            case DateTime { Kind: DateTimeKind.Unspecified } unzoned: return unzoned;
            case DateTime dateTime: date = new DateTimeOffset(dateTime); break;
            case DateTimeOffset offset: date = offset; break;
            default: return null;
        }
        // Midnight UTC is a date without a time, which is the same day in every timezone
        return date.Offset == TimeSpan.Zero && date.TimeOfDay == TimeSpan.Zero
            ? date.DateTime
            : TimeZoneInfo.ConvertTime(date, timeZone).DateTime;
    }

    static string FormatDate(DateTime date) => date.TimeOfDay == TimeSpan.Zero
        ? TextUtils.FormatDate(date)
        : TextUtils.FormatDate(date) + date.ToString(" HH:mm", CultureInfo.InvariantCulture);

    static string FormatDate(DateTime date, Dictionary<string, string> options)
    {
        var culture = CultureInfo.CurrentCulture;
        // e.g. "dddd, MMMM d, yyyy" without the day of the week
        var longDate = Regex.Replace(culture.DateTimeFormat.LongDatePattern, @"\W*dddd\W*", "");
        var text = new List<string>();
        if (options.TryGetValue("dateStyle", out var dateStyle) || !options.ContainsKey("timeStyle"))
        {
            text.Add(date.ToString(dateStyle switch
            {
                "full" => culture.DateTimeFormat.LongDatePattern,
                "long" => longDate,
                "medium" => longDate.Replace("MMMM", "MMM"),
                "short" => "d",
                _ => options.Count > 0 ? longDate.Replace("MMMM", "MMM") : "d",
            }, culture));
        }
        if (options.TryGetValue("timeStyle", out var timeStyle))
            text.Add(date.ToString(timeStyle == "short" ? "t" : "T", culture));
        return string.Join(" ", text);
    }

    public static string FormatRelativeTime(TimeSpan span)
    {
        var abs = span.Duration();
        var (value, unit) = abs switch
        {
            _ when abs.TotalDays >= 365 => (abs.TotalDays / 365, "year"),
            _ when abs.TotalDays >= 30 => (abs.TotalDays / 30, "month"),
            _ when abs.TotalDays >= 1 => (abs.TotalDays, "day"),
            _ when abs.TotalHours >= 1 => (abs.TotalHours, "hour"),
            _ when abs.TotalMinutes >= 1 => (abs.TotalMinutes, "minute"),
            _ => (0, ""),
        };
        if (unit == "")
            return "now";
        var count = (int)Math.Floor(value);
        var text = $"{count} {unit}{(count == 1 ? "" : "s")}";
        return span < TimeSpan.Zero ? $"{text} ago" : $"in {text}";
    }

    static string? FormatNumber(decimal value, Dictionary<string, string> options)
    {
        var culture = CultureInfo.CurrentCulture;
        var digits = options.TryGetValue("maximumFractionDigits", out var max) && int.TryParse(max, out var maxDigits) ? $"{maxDigits}" : "";
        switch (options.GetValueOrDefault("style"))
        {
            case "currency" when options.TryGetValue("currency", out var currency):
                var format = (NumberFormatInfo)culture.NumberFormat.Clone();
                format.CurrencySymbol = CurrencySymbol(currency);
                format.CurrencyDecimalDigits = currency is "JPY" or "KRW" or "VND" or "CLP" ? 0 : 2;
                format.CurrencyNegativePattern = 1;
                return value.ToString("C" + digits, format);
            case "percent":
                return value.ToString("P" + (digits == "" ? "0" : digits), culture);
            case null when options.Keys.All(x => x == "maximumFractionDigits"):
                return value.ToString(digits == "" ? "#,0.###" : "#,0." + new string('#', int.Parse(digits)), culture);
            default:
                return null;
        }
    }

    static readonly ConcurrentDictionary<string, string> currencySymbols = new();
    static string CurrencySymbol(string currency) => currencySymbols.GetOrAdd(currency, code =>
    {
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            try
            {
                var region = new RegionInfo(culture.Name);
                // The symbol used where the currency is from, e.g. $ is US$ in other countries
                if (region.ISOCurrencySymbol == code && code.StartsWith(region.TwoLetterISORegionName))
                    return region.CurrencySymbol;
            }
            catch (ArgumentException) { }
        }
        return code == "EUR" ? "€" : code + " ";
    });

    static readonly Regex Option = new(@"(\w+)\s*:\s*(?:'([^']*)'|""([^""]*)""|([^,}\s]+))");
    static Dictionary<string, string> ParseOptions(string? options)
    {
        var to = new Dictionary<string, string>();
        foreach (Match match in Option.Matches(options ?? ""))
            to[match.Groups[1].Value] = match.Groups[2].Value + match.Groups[3].Value + match.Groups[4].Value;
        return to;
    }
}
