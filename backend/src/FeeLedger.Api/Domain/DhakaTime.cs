using System.Globalization;

namespace FeeLedger.Api.Domain;

/// <summary>
/// Business days are Bangladesh days (Asia/Dhaka), whatever timezone the server runs in.
/// Everything is stored in UTC; this class only converts at the edges.
/// </summary>
public static class DhakaTime
{
    public static readonly TimeZoneInfo Zone = ResolveZone();

    private static TimeZoneInfo ResolveZone()
    {
        // IANA id works on Linux/macOS and on Windows with ICU (.NET 6+). "Bangladesh Standard Time" is the Windows id.
        foreach (var id in new[] { "Asia/Dhaka", "Bangladesh Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }
        // Bangladesh has had no DST since 2009, so a fixed +06:00 is a correct fallback (e.g. minimal containers without tzdata).
        return TimeZoneInfo.CreateCustomTimeZone("Asia/Dhaka", TimeSpan.FromHours(6), "Asia/Dhaka", "BST");
    }

    public static DateOnly Today(DateTimeOffset utcNow) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utcNow, Zone).DateTime);

    public static DateOnly DateOf(DateTimeOffset instant) => Today(instant);

    /// <summary>Half-open UTC range [start, end) covering the given Dhaka calendar day.</summary>
    public static (DateTimeOffset StartUtc, DateTimeOffset EndUtc) DayRangeUtc(DateOnly day)
    {
        var localMidnight = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var start = TimeZoneInfo.ConvertTimeToUtc(localMidnight, Zone);
        var end = TimeZoneInfo.ConvertTimeToUtc(localMidnight.AddDays(1), Zone);
        return (new DateTimeOffset(start, TimeSpan.Zero), new DateTimeOffset(end, TimeSpan.Zero));
    }

    /// <summary>
    /// Parses an ISO-8601 timestamp. A value with an offset or "Z" is taken as is; a value without one
    /// (e.g. "2026-12-12T10:30") is read as Dhaka wall-clock time, never as server-local time.
    /// </summary>
    public static bool TryParseInstant(string? text, out DateTimeOffset utc)
    {
        utc = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();

        var hasOffset = text.EndsWith('Z') || text.EndsWith('z') || HasExplicitOffset(text);
        if (hasOffset)
        {
            if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto)) return false;
            utc = dto.ToUniversalTime();
            return true;
        }

        if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) return false;
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        utc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, Zone), TimeSpan.Zero);
        return true;
    }

    private static bool HasExplicitOffset(string text)
    {
        var t = text.IndexOf('T');
        if (t < 0) t = text.IndexOf(' ');
        if (t < 0) return false;
        var timePart = text[(t + 1)..];
        return timePart.Contains('+') || timePart.Contains('-');
    }

    /// <summary>ISO string in +06:00, used in API responses so humans reading JSON see Dhaka time too.</summary>
    public static DateTimeOffset ToDhaka(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, Zone);
}
