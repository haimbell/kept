using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;

namespace Kept.Api.Holidays;

/// <param name="Public">A public holiday (not a bank, school or observance day): it starts as a day off.</param>
public sealed record HolidayEntry(DateOnly Date, string Name, string? LocalName, bool Public);

public sealed record HolidayCountry(string Code, string Name);

/// <summary>Where the public holiday lists come from.</summary>
public interface IHolidaySource
{
    /// <summary>The nationwide holidays of one country and year; empty when the source doesn't cover that country.</summary>
    Task<IReadOnlyList<HolidayEntry>> HolidaysAsync(string country, int year, CancellationToken ct);

    /// <summary>The countries the source covers, by name.</summary>
    Task<IReadOnlyList<HolidayCountry>> CountriesAsync(CancellationToken ct);
}

public sealed class HolidayOptions
{
    public const string Section = "Kept:Holidays";

    /// <summary>The Nager.Date API (free, no key). Point it elsewhere to self-host the list.</summary>
    public string BaseUrl { get; set; } = "https://date.nager.at";

    /// <summary>Hebcal, for Israel (the Hebrew calendar).</summary>
    public string HebcalUrl { get; set; } = "https://www.hebcal.com";

    /// <summary>How often each org's lists are refreshed and people's holidays re-applied. 0 turns the job off.</summary>
    public int IntervalHours { get; set; } = 6;
}

/// <summary>
/// date.nager.at: public holidays for about 120 countries. Only nationwide days are kept: a state or county holiday
/// (a US state's) is left for the admin to add by hand.
/// </summary>
public sealed class NagerHolidaySource(HttpClient http, Microsoft.Extensions.Options.IOptions<HolidayOptions> options) : IHolidaySource
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private string Base => options.Value.BaseUrl.TrimEnd('/');

    public async Task<IReadOnlyList<HolidayEntry>> HolidaysAsync(string country, int year, CancellationToken ct)
    {
        using var response = await http.GetAsync($"{Base}/api/v3/PublicHolidays/{year}/{country}", ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent)
        {
            return [];
        }

        response.EnsureSuccessStatusCode();
        var days = await response.Content.ReadFromJsonAsync<List<NagerHoliday>>(Json, ct) ?? [];
        return [.. days.Where(d => d.Global)
            .Select(d => new HolidayEntry(d.Date, d.Name, d.LocalName == d.Name ? null : d.LocalName, d.Types?.Contains("Public") ?? true))
            .DistinctBy(d => d.Date)];
    }

    public async Task<IReadOnlyList<HolidayCountry>> CountriesAsync(CancellationToken ct) =>
        [.. (await http.GetFromJsonAsync<List<NagerCountry>>($"{Base}/api/v3/AvailableCountries", Json, ct) ?? [])
            .Select(c => new HolidayCountry(c.CountryCode, c.Name)).OrderBy(c => c.Name)];

    private sealed record NagerHoliday(DateOnly Date, string Name, string? LocalName, bool Global, List<string>? Types);

    private sealed record NagerCountry(string CountryCode, string Name);
}

/// <summary>
/// What was fetched this run of the app, so a page load doesn't call out again: the country list, and when each
/// country and year was last tried (a country the source doesn't cover is tried again a day later, not on every load).
/// </summary>
public sealed class HolidayMemo
{
    public ConcurrentDictionary<(Guid Org, string Country, int Year), DateTimeOffset> Tried { get; } = new();

    public IReadOnlyList<HolidayCountry>? Countries { get; set; }
}

/// <summary>
/// Hebcal (hebcal.com, CC BY 4.0, free, no key): Israel's holidays, which follow the Hebrew calendar and which
/// date.nager.at doesn't have. The statutory rest days (Hebcal's yom tov in Israel) and Independence Day are public
/// holidays; their eves are listed for the admin to tick, as many companies give a short or free day.
/// </summary>
public sealed class HebcalHolidaySource(HttpClient http, Microsoft.Extensions.Options.IOptions<HolidayOptions> options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<HolidayEntry>> HolidaysAsync(int year, CancellationToken ct)
    {
        var url = $"{options.Value.HebcalUrl.TrimEnd('/')}/hebcal?v=1&cfg=json&year={year}&i=on&maj=on&mod=on&min=off&nx=off&mf=off&ss=off&c=off&s=off&lg=s";
        var doc = await http.GetFromJsonAsync<HebcalResponse>(url, Json, ct);
        return Parse(doc?.Items ?? []);
    }

    /// <summary>The days off and their eves, from Hebcal's items (each yom tov, Independence Day, and the eve before one).</summary>
    public static IReadOnlyList<HolidayEntry> Parse(IReadOnlyList<HebcalItem> items)
    {
        var days = new List<HolidayEntry>();
        foreach (var i in items.Where(i => i.Category == "holiday" && DateOnly.TryParse(i.Date, out _)))
        {
            var date = DateOnly.Parse(i.Date);
            var name = System.Text.RegularExpressions.Regex.Replace(i.Title, @"\s\d{4}$", "");
            var hebrew = i.Hebrew is null ? null : System.Text.RegularExpressions.Regex.Replace(i.Hebrew, @"\s\S+״\S$", "");
            if (i.Yomtov == true || name.StartsWith("Yom HaAtzma", StringComparison.Ordinal))
            {
                days.Add(new HolidayEntry(date, name, hebrew, true));
            }
            else if (name.StartsWith("Erev ", StringComparison.Ordinal)
                     && items.Any(n => n.Yomtov == true && DateOnly.TryParse(n.Date, out var d) && d == date.AddDays(1)))
            {
                days.Add(new HolidayEntry(date, name, hebrew, false));
            }
        }

        return [.. days.DistinctBy(d => d.Date)];
    }

    public sealed record HebcalItem(string Title, string Date, string? Category, bool? Yomtov, string? Hebrew);

    private sealed record HebcalResponse(List<HebcalItem>? Items);
}

/// <summary>
/// Picks the list for each country: Hebcal for Israel, date.nager.at for the rest. A country neither covers gets an
/// empty list, and the admin adds its days by hand.
/// </summary>
public sealed class RoutedHolidaySource(NagerHolidaySource nager, HebcalHolidaySource hebcal) : IHolidaySource
{
    public const string Israel = "IL";

    public Task<IReadOnlyList<HolidayEntry>> HolidaysAsync(string country, int year, CancellationToken ct) =>
        country == Israel ? hebcal.HolidaysAsync(year, ct) : nager.HolidaysAsync(country, year, ct);

    public async Task<IReadOnlyList<HolidayCountry>> CountriesAsync(CancellationToken ct)
    {
        var countries = await nager.CountriesAsync(ct);
        return countries.Any(c => c.Code == Israel) ? countries : [.. countries.Append(new HolidayCountry(Israel, "Israel")).OrderBy(c => c.Name)];
    }

    /// <summary>Where a country's list comes from, to credit it on the page.</summary>
    public static string For(string country) => country == Israel ? "hebcal.com" : "date.nager.at";
}
