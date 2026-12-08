using Kept.Core.Organisations;

namespace Kept.Core.Calendar;

/// <summary>
/// A public holiday in one country, as this company keeps it. Fetched once a year from a public list, or added by an
/// admin (a day a government proclaims at short notice). Everyone working from that country gets the days that are
/// <see cref="Off"/> as Holiday time off, so nobody has to put them in their own calendar.
/// </summary>
public sealed class PublicHoliday : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }

    /// <summary>ISO 3166-1 alpha-2, upper case ("MT").</summary>
    public required string Country { get; init; }

    public DateOnly Date { get; init; }

    /// <summary>The English name ("Independence Day").</summary>
    public required string Name { get; set; }

    /// <summary>The name in the country's language, when the list has one.</summary>
    public string? LocalName { get; set; }

    /// <summary>The company gives the day off. The admin decides; the fetch only sets the first value.</summary>
    public bool Off { get; set; }

    /// <summary>An admin added it by hand: the yearly fetch never touches it, and it can be removed.</summary>
    public bool Manual { get; init; }
}

/// <summary>Where people work from, for public holidays.</summary>
public static class Countries
{
    /// <summary>The calendar event id of a holiday Kept adds to a person's calendar ("holiday:MT:2026-12-13").</summary>
    public static string EventId(string country, DateOnly date) => $"{HolidayPrefix}{country}:{date:yyyy-MM-dd}";

    public const string HolidayPrefix = "holiday:";

    /// <summary>
    /// Whether public holidays there start as days off. Not in Ukraine: under martial law they have been working days
    /// since 2022, so the admin ticks them only if the company gives them anyway.
    /// </summary>
    public static bool OffByDefault(string country) => country != "UA";

    /// <summary>A two-letter country code, upper case, or null when <paramref name="code"/> isn't one.</summary>
    public static string? Normalise(string? code) =>
        code?.Trim() is { Length: 2 } c && c.All(char.IsAsciiLetter) ? c.ToUpperInvariant() : null;

    /// <summary>
    /// The country a time zone is in, for the default until an admin says otherwise. Null where a zone spans several
    /// countries or isn't listed: that person gets no public holidays until an admin picks their country.
    /// </summary>
    public static string? FromTimeZone(string? timeZone) =>
        timeZone is not null && ZoneCountries.TryGetValue(timeZone, out var country) ? country : null;

    private static readonly Dictionary<string, string> ZoneCountries = new(StringComparer.OrdinalIgnoreCase)
    {
        // Europe
        ["Europe/Malta"] = "MT", ["Europe/Kyiv"] = "UA", ["Europe/Kiev"] = "UA", ["Europe/Uzhgorod"] = "UA", ["Europe/Zaporozhye"] = "UA",
        ["Europe/London"] = "GB", ["Europe/Dublin"] = "IE", ["Europe/Lisbon"] = "PT", ["Europe/Madrid"] = "ES", ["Europe/Paris"] = "FR",
        ["Europe/Brussels"] = "BE", ["Europe/Amsterdam"] = "NL", ["Europe/Luxembourg"] = "LU", ["Europe/Berlin"] = "DE",
        ["Europe/Zurich"] = "CH", ["Europe/Vienna"] = "AT", ["Europe/Rome"] = "IT", ["Europe/Prague"] = "CZ", ["Europe/Warsaw"] = "PL",
        ["Europe/Budapest"] = "HU", ["Europe/Bratislava"] = "SK", ["Europe/Ljubljana"] = "SI", ["Europe/Zagreb"] = "HR",
        ["Europe/Belgrade"] = "RS", ["Europe/Sofia"] = "BG", ["Europe/Bucharest"] = "RO", ["Europe/Chisinau"] = "MD",
        ["Europe/Athens"] = "GR", ["Asia/Nicosia"] = "CY", ["Europe/Istanbul"] = "TR", ["Europe/Copenhagen"] = "DK",
        ["Europe/Oslo"] = "NO", ["Europe/Stockholm"] = "SE", ["Europe/Helsinki"] = "FI", ["Europe/Tallinn"] = "EE",
        ["Europe/Riga"] = "LV", ["Europe/Vilnius"] = "LT", ["Europe/Tbilisi"] = "GE", ["Asia/Tbilisi"] = "GE", ["Asia/Yerevan"] = "AM",
        // Middle East, Africa
        ["Asia/Jerusalem"] = "IL", ["Asia/Tel_Aviv"] = "IL", ["Asia/Dubai"] = "AE", ["Africa/Cairo"] = "EG", ["Africa/Johannesburg"] = "ZA",
        ["Africa/Lagos"] = "NG", ["Africa/Nairobi"] = "KE", ["Africa/Casablanca"] = "MA",
        // Asia, Pacific
        ["Asia/Manila"] = "PH", ["Asia/Singapore"] = "SG", ["Asia/Kuala_Lumpur"] = "MY", ["Asia/Bangkok"] = "TH", ["Asia/Ho_Chi_Minh"] = "VN",
        ["Asia/Jakarta"] = "ID", ["Asia/Kolkata"] = "IN", ["Asia/Calcutta"] = "IN", ["Asia/Karachi"] = "PK", ["Asia/Dhaka"] = "BD",
        ["Asia/Hong_Kong"] = "HK", ["Asia/Shanghai"] = "CN", ["Asia/Taipei"] = "TW", ["Asia/Seoul"] = "KR", ["Asia/Tokyo"] = "JP",
        ["Australia/Sydney"] = "AU", ["Australia/Melbourne"] = "AU", ["Australia/Brisbane"] = "AU", ["Australia/Perth"] = "AU",
        ["Australia/Adelaide"] = "AU", ["Pacific/Auckland"] = "NZ",
        // Americas
        ["America/New_York"] = "US", ["America/Detroit"] = "US", ["America/Chicago"] = "US", ["America/Denver"] = "US",
        ["America/Phoenix"] = "US", ["America/Los_Angeles"] = "US", ["America/Anchorage"] = "US", ["Pacific/Honolulu"] = "US",
        ["America/Indiana/Indianapolis"] = "US", ["America/Kentucky/Louisville"] = "US", ["America/Boise"] = "US",
        ["America/Toronto"] = "CA", ["America/Vancouver"] = "CA", ["America/Edmonton"] = "CA", ["America/Winnipeg"] = "CA",
        ["America/Halifax"] = "CA", ["America/Mexico_City"] = "MX", ["America/Bogota"] = "CO", ["America/Lima"] = "PE",
        ["America/Santiago"] = "CL", ["America/Argentina/Buenos_Aires"] = "AR", ["America/Buenos_Aires"] = "AR",
        ["America/Sao_Paulo"] = "BR", ["America/Montevideo"] = "UY",
    };
}

public static class PublicHolidayRules
{
    /// <summary>
    /// Kept's public holiday wins over the person's own calendar for the same day: an all-day calendar event that lies
    /// within one of Kept's holidays (a holiday from their Google holiday calendar, an out-of-office for it) is dropped,
    /// so the day shows and plans once, as the public holiday. Longer leave around it stays.
    /// </summary>
    public static List<CalendarEvent> KeptWins(IReadOnlyCollection<CalendarEvent> events)
    {
        var holidays = events.Where(e => e.IsPublicHoliday && e.Kind == CalendarEventKind.Holiday).ToList();
        return holidays.Count == 0
            ? [.. events]
            : [.. events.Where(e => e.IsPublicHoliday || !e.AllDay
                || !holidays.Any(h => h.UserId == e.UserId && h.Start <= e.Start && e.End <= h.End))];
    }
}
