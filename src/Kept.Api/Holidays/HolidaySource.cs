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
