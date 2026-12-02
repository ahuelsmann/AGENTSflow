using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class ClaudeMonitorProvider
{
    private static DateTimeOffset? TryGetTimestamp(JsonElement root)
    {
        var raw = GetString(root, "timestamp");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    private static string? ExtractRateLimitReset(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in content.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !string.Equals(GetString(item, "type"), "text", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var text = GetString(item, "text");
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            var match = RateLimitResetRegex().Match(text);
            if (match.Success)
            {
                var captured = match.Groups["resetEn"].Success
                    ? match.Groups["resetEn"].Value
                    : match.Groups["resetDe"].Value;
                return captured.Trim();
            }
        }

        return null;
    }

    private static string? FilterActiveRateLimitResetLabel(
        string? rateLimitResetLabel,
        DateTimeOffset? anchorTimestampUtc,
        DateTimeOffset now,
        bool requireVerifiableFutureDeadline)
    {
        if (string.IsNullOrWhiteSpace(rateLimitResetLabel))
        {
            return null;
        }

        if (TryResolveRateLimitResetUtc(rateLimitResetLabel, anchorTimestampUtc, out var resetUtc))
        {
            return resetUtc > now ? rateLimitResetLabel : null;
        }

        return requireVerifiableFutureDeadline ? null : rateLimitResetLabel;
    }

    internal static bool TryResolveRateLimitResetUtc(
        string resetLabel,
        DateTimeOffset? eventTimestampUtc,
        out DateTimeOffset resetUtc)
    {
        resetUtc = default;
        if (string.IsNullOrWhiteSpace(resetLabel))
        {
            return false;
        }

        var trimmed = resetLabel.Trim();
        if (TryParseIsoTimestamp(trimmed, out resetUtc))
        {
            return true;
        }

        if (!TryExtractTimeZone(trimmed, out var coreLabel, out var zone))
        {
            return false;
        }

        var normalized = NormalizeDateTimeLabel(coreLabel);
        if (TryParseExplicitDateAndTime(normalized, eventTimestampUtc, zone, out resetUtc))
        {
            return true;
        }

        return TryParseTimeOnly(normalized, eventTimestampUtc, zone, out resetUtc);
    }

    private static bool TryParseIsoTimestamp(string text, out DateTimeOffset resetUtc)
    {
        resetUtc = default;
        if (!IsoTimestampPrefixRegex().IsMatch(text))
        {
            return false;
        }

        if (!DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal,
            out var parsed))
        {
            return false;
        }

        resetUtc = parsed.ToUniversalTime();
        return true;
    }

    private static bool TryExtractTimeZone(string label, out string coreLabel, out TimeZoneInfo zone)
    {
        var match = TrailingTimeZoneRegex().Match(label);
        if (!match.Success)
        {
            coreLabel = label;
            zone = TimeZoneInfo.Local;
            return true;
        }

        coreLabel = match.Groups["core"].Value.Trim();
        var tzName = match.Groups["tz"].Value.Trim();
        if (string.Equals(tzName, "UTC", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(tzName, "GMT", StringComparison.OrdinalIgnoreCase))
        {
            zone = TimeZoneInfo.Utc;
            return true;
        }

        if (TimeZoneInfo.TryFindSystemTimeZoneById(tzName, out var resolved))
        {
            zone = resolved;
            return true;
        }

        zone = TimeZoneInfo.Utc;
        return false;
    }

    private static string NormalizeDateTimeLabel(string coreLabel)
    {
        var stripped = TrailingUhrRegex().Replace(coreLabel, string.Empty).Trim();
        stripped = LeadingWeekdayPrefixRegex().Replace(stripped, string.Empty).Trim();
        return AtSeparatorRegex().Replace(stripped, ", ");
    }

    private static bool TryParseExplicitDateAndTime(
        string normalized,
        DateTimeOffset? eventTimestampUtc,
        TimeZoneInfo zone,
        out DateTimeOffset resetUtc)
    {
        if (TryParseNumericDateAndTime(normalized, zone, out resetUtc))
        {
            return true;
        }

        return TryParseMonthNameDateAndTime(normalized, eventTimestampUtc, zone, out resetUtc);
    }

    private static bool TryParseNumericDateAndTime(string text, TimeZoneInfo zone, out DateTimeOffset resetUtc)
    {
        resetUtc = default;
        var isoMatch = NumericIsoDateTimeRegex().Match(text);
        if (isoMatch.Success)
        {
            return TryBuildDatedResetUtc(isoMatch, zone, out resetUtc);
        }

        var euMatch = NumericEuDateTimeRegex().Match(text);
        return euMatch.Success && TryBuildDatedResetUtc(euMatch, zone, out resetUtc);
    }

    private static bool TryBuildDatedResetUtc(Match match, TimeZoneInfo zone, out DateTimeOffset resetUtc)
    {
        resetUtc = default;
        if (!int.TryParse(match.Groups["y"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var year) ||
            !int.TryParse(match.Groups["mo"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var month) ||
            !int.TryParse(match.Groups["d"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var day) ||
            !TryParseTimeOfDay(match.Groups["t"].Value, out var tod))
        {
            return false;
        }

        return TryCreateZoneUtc(year, month, day, tod, zone, out resetUtc);
    }

    private static bool TryParseMonthNameDateAndTime(
        string text,
        DateTimeOffset? eventTimestampUtc,
        TimeZoneInfo zone,
        out DateTimeOffset resetUtc)
    {
        resetUtc = default;
        var match = EnglishMonthDateTimeRegex().Match(text);
        if (!match.Success)
        {
            match = GermanMonthDateTimeRegex().Match(text);
        }

        if (!match.Success ||
            !TryResolveMonthNumber(match.Groups["mon"].Value, out var month) ||
            !int.TryParse(match.Groups["d"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var day) ||
            !TryParseTimeOfDay(match.Groups["t"].Value, out var tod))
        {
            return false;
        }

        int year;
        if (match.Groups["y"].Success)
        {
            if (!int.TryParse(match.Groups["y"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out year))
            {
                return false;
            }
        }
        else if (eventTimestampUtc.HasValue)
        {
            year = ResolveAnchoredYear(eventTimestampUtc.Value, zone, month);
        }
        else
        {
            return false;
        }

        return TryCreateZoneUtc(year, month, day, tod, zone, out resetUtc);
    }

    private static int ResolveAnchoredYear(DateTimeOffset eventTimestampUtc, TimeZoneInfo zone, int targetMonth)
    {
        var eventLocal = TimeZoneInfo.ConvertTime(eventTimestampUtc, zone);
        var year = eventLocal.Year;
        if (targetMonth < eventLocal.Month - 6)
        {
            year++;
        }
        else if (targetMonth > eventLocal.Month + 6)
        {
            year--;
        }

        return year;
    }

    private static bool TryParseTimeOnly(
        string normalized,
        DateTimeOffset? eventTimestampUtc,
        TimeZoneInfo zone,
        out DateTimeOffset resetUtc)
    {
        resetUtc = default;
        if (!eventTimestampUtc.HasValue || !TryParseTimeOfDay(normalized, out var tod))
        {
            return false;
        }

        var eventLocal = TimeZoneInfo.ConvertTime(eventTimestampUtc.Value, zone);
        var candidateDate = tod <= eventLocal.TimeOfDay
            ? eventLocal.Date.AddDays(1)
            : eventLocal.Date;
        resetUtc = ConvertZoneLocalToUtc(candidateDate.Add(tod), zone);
        return true;
    }

    private static bool TryParseTimeOfDay(string text, out TimeSpan timeOfDay)
    {
        timeOfDay = default;
        var match = TimeOfDayRegex().Match(text.Trim());
        if (!match.Success ||
            !int.TryParse(match.Groups["h"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hour))
        {
            return false;
        }

        var minute = 0;
        if (match.Groups["m"].Success &&
            !int.TryParse(match.Groups["m"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out minute))
        {
            return false;
        }

        if (minute is < 0 or > 59)
        {
            return false;
        }

        if (match.Groups["ampm"].Success)
        {
            if (hour is < 1 or > 12)
            {
                return false;
            }

            var isPm = string.Equals(match.Groups["ampm"].Value, "pm", StringComparison.OrdinalIgnoreCase);
            hour = (hour % 12) + (isPm ? 12 : 0);
            timeOfDay = new TimeSpan(hour, minute, 0);
            return true;
        }

        if (!match.Groups["m"].Success || hour is < 0 or > 23)
        {
            return false;
        }

        timeOfDay = new TimeSpan(hour, minute, 0);
        return true;
    }

    private static bool TryCreateZoneUtc(
        int year,
        int month,
        int day,
        TimeSpan tod,
        TimeZoneInfo zone,
        out DateTimeOffset resetUtc)
    {
        resetUtc = default;
        if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        var localDateTime = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Unspecified).Add(tod);
        resetUtc = ConvertZoneLocalToUtc(localDateTime, zone);
        return true;
    }

    private static DateTimeOffset ConvertZoneLocalToUtc(DateTime localDateTime, TimeZoneInfo zone)
    {
        var unspecified = DateTime.SpecifyKind(localDateTime, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(unspecified))
        {
            unspecified = unspecified.AddHours(1);
        }

        var offset = zone.GetUtcOffset(unspecified);
        return new DateTimeOffset(unspecified, offset).ToUniversalTime();
    }

    private static bool TryResolveMonthNumber(string rawMonth, out int month)
    {
        return MonthLookup.TryGetValue(rawMonth.Trim().TrimEnd('.'), out month);
    }

    private static readonly Dictionary<string, int> MonthLookup = new(StringComparer.OrdinalIgnoreCase)
    {
        ["jan"] = 1, ["january"] = 1, ["januar"] = 1,
        ["feb"] = 2, ["february"] = 2, ["februar"] = 2,
        ["mar"] = 3, ["march"] = 3, ["mär"] = 3, ["märz"] = 3, ["mrz"] = 3,
        ["apr"] = 4, ["april"] = 4,
        ["may"] = 5, ["mai"] = 5,
        ["jun"] = 6, ["june"] = 6, ["juni"] = 6,
        ["jul"] = 7, ["july"] = 7, ["juli"] = 7,
        ["aug"] = 8, ["august"] = 8,
        ["sep"] = 9, ["sept"] = 9, ["september"] = 9,
        ["oct"] = 10, ["october"] = 10, ["okt"] = 10, ["oktober"] = 10,
        ["nov"] = 11, ["november"] = 11,
        ["dec"] = 12, ["december"] = 12, ["dez"] = 12, ["dezember"] = 12
    };

    [GeneratedRegex(
        @"(?:(?:5-hour limit|weekly limit|monthly limit|usage limit|spend limit).*?resets\s+(?<resetEn>[^\r\n]+)|(?:Ausgabenlimit|Nutzungslimit).*?wird\s+am\s+(?<resetDe>[^\r\n]+?)(?=\s+zurückgesetzt|\r|\n|$))",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex RateLimitResetRegex();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}", RegexOptions.CultureInvariant)]
    private static partial Regex IsoTimestampPrefixRegex();

    [GeneratedRegex(@"^(?<core>.+?)\s*\((?<tz>[^()]+)\)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingTimeZoneRegex();

    [GeneratedRegex(@"\s*Uhr\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingUhrRegex();

    [GeneratedRegex(@"^(?:[A-Za-zÄÖÜäöü]{2,9}\.?,\s*)", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingWeekdayPrefixRegex();

    [GeneratedRegex(@"\s+at\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AtSeparatorRegex();

    [GeneratedRegex(@"^(?<y>\d{4})-(?<mo>\d{1,2})-(?<d>\d{1,2})[\s,]+(?<t>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex NumericIsoDateTimeRegex();

    [GeneratedRegex(@"^(?<d>\d{1,2})\.(?<mo>\d{1,2})\.(?<y>\d{4})[\s,]+(?<t>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex NumericEuDateTimeRegex();

    [GeneratedRegex(@"^(?<mon>[A-Za-z]+)\.?\s+(?<d>\d{1,2})(?:,?\s*(?<y>\d{4}))?[\s,]+(?<t>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex EnglishMonthDateTimeRegex();

    [GeneratedRegex(@"^(?<d>\d{1,2})\.\s*(?<mon>[A-Za-zÄÖÜäöü]+)\.?(?:,?\s*(?<y>\d{4}))?[\s,]+(?<t>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex GermanMonthDateTimeRegex();

    [GeneratedRegex(@"^(?<h>\d{1,2})(?::(?<m>\d{2}))?(?:\s*(?<ampm>am|pm))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TimeOfDayRegex();
}
