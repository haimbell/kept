using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Calendar;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Holidays;

public sealed record HolidayDto(Guid Id, DateOnly Date, string Name, string? LocalName, bool Off, bool Manual);

public sealed record HolidayPersonDto(Guid Id, string Name);

/// <param name="Covered">The public list has days for this country; false: only days an admin added (or not fetched yet).</param>
/// <param name="Source">Where its list comes from ("date.nager.at", "hebcal.com"), credited on the page.</param>
public sealed record HolidayCountryDto(string Code, string Name, IReadOnlyList<HolidayPersonDto> People, IReadOnlyList<HolidayDto> Holidays, bool Covered,
    string Source);

/// <param name="Unplaced">People whose country Kept can't tell from their time zone: no holidays until an admin picks one.</param>
/// <param name="FetchFailed">The holiday source couldn't be reached just now; what is stored still applies.</param>
/// <param name="Year">The calendar year shown; null for the days ahead (<paramref name="From"/> to <paramref name="To"/>).</param>
public sealed record HolidaysDto(int? Year, DateOnly From, DateOnly To, IReadOnlyList<HolidayCountryDto> Countries, IReadOnlyList<HolidayPersonDto> Unplaced,
    IReadOnlyList<HolidayCountry> Available, bool FetchFailed);

public sealed record HolidayOffRequest(bool Off);

public sealed record AddHolidayRequest(string Country, DateOnly Date, string Name);

public sealed record PersonCountryRequest(string? Country);

/// <summary>
/// Public holidays (Admin → Public holidays, issue #162). The countries people work from, each with its holidays for a
/// year; the admin unticks the days the company doesn't give off and adds days the list doesn't have. Every change
/// goes straight to everyone's calendar in Kept. Also where an admin sets the country someone works from.
/// </summary>
public sealed class HolidaysModule : IEndpointModule
{
    /// <summary>How far ahead the page looks by default.</summary>
    public const int DaysAhead = 60;

    public void Map(IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/admin/holidays").RequireAuthorization();

        // A calendar year, or without one the days ahead: today and the next DaysAhead - 1 days.
        admin.MapGet("/", async (int? year, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, HolidayService holidays, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsAdmin)
            {
                return Results.Forbid();
            }

            var fetched = await holidays.RefreshAsync(ct);
            await holidays.ApplyAsync(ct);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Teams.TeamLoadService.Zone(me.TimeZoneId)).DateTime);
            var (from, to) = year is { } y ? (new DateOnly(y, 1, 1), new DateOnly(y, 12, 31)) : (today, today.AddDays(DaysAhead - 1));
            return Results.Ok(await LoadAsync(db, holidays, year, from, to, !fetched, ct));
        });

        // The countries the public list covers, for the country picker in People and teams.
        admin.MapGet("/countries", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, HolidayService holidays, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            return me.IsAdmin ? Results.Ok(await holidays.AvailableAsync(ct)) : Results.Forbid();
        });

        admin.MapPut("/{id:guid}", async (Guid id, HolidayOffRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, HolidayService holidays, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsAdmin)
            {
                return Results.Forbid();
            }

            var day = await db.PublicHolidays.SingleOrDefaultAsync(h => h.Id == id, ct);
            if (day is null)
            {
                return Results.NotFound();
            }

            day.Off = request.Off;
            await db.SaveChangesAsync(ct);
            await holidays.ApplyAsync(ct);
            return Results.Ok(Dto(day));
        });

        // A day the list doesn't have: a holiday proclaimed at short notice, or a regional one the company gives.
        admin.MapPost("/", async (AddHolidayRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, HolidayService holidays, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsAdmin)
            {
                return Results.Forbid();
            }

            var errors = new Dictionary<string, string[]>();
            var country = Countries.Normalise(request.Country);
            var name = request.Name?.Trim() ?? "";
            if (country is null)
            {
                errors["country"] = ["Give a two-letter country code."];
            }

            if (name.Length is 0 or > 200)
            {
                errors["name"] = ["Required, at most 200 characters."];
            }

            if (country is not null && await db.PublicHolidays.AnyAsync(h => h.Country == country && h.Date == request.Date, ct))
            {
                errors["date"] = ["This day is on the list already."];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var day = new PublicHoliday { OrgId = me.OrgId, Country = country!, Date = request.Date, Name = name, Off = true, Manual = true };
            db.PublicHolidays.Add(day);
            await db.SaveChangesAsync(ct);
            await holidays.ApplyAsync(ct);
            return Results.Created($"/api/admin/holidays/{day.Id}", Dto(day));
        });

        // Only days an admin added: a fetched day is unticked instead, or it would come back with the next fetch.
        admin.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, HolidayService holidays, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsAdmin)
            {
                return Results.Forbid();
            }

            var day = await db.PublicHolidays.SingleOrDefaultAsync(h => h.Id == id, ct);
            if (day is null)
            {
                return Results.NotFound();
            }

            if (!day.Manual)
            {
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Only days added by hand can be removed. Untick it instead.");
            }

            db.PublicHolidays.Remove(day);
            await db.SaveChangesAsync(ct);
            await holidays.ApplyAsync(ct);
            return Results.NoContent();
        });

        // The country someone works from; null goes back to the one their time zone is in.
        app.MapPut("/api/people/{id:guid}/country", async (Guid id, PersonCountryRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            HolidayService holidays, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsAdmin)
            {
                return Results.Forbid();
            }

            var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id && u.OrgId == me.OrgId, ct);
            if (user is null)
            {
                return Results.NotFound();
            }

            var country = Countries.Normalise(request.Country);
            if (request.Country is not null && country is null)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["country"] = ["Give a two-letter country code."] });
            }

            user.Country = country;
            await db.SaveChangesAsync(ct);
            await holidays.RefreshAsync(ct);
            await holidays.ApplyAsync(ct);
            return Results.Ok(new { country = user.Country, countryInUse = HolidayService.CountryOf(user) });
        }).RequireAuthorization();
    }

    private static HolidayDto Dto(PublicHoliday h) => new(h.Id, h.Date, h.Name, h.LocalName, h.Off, h.Manual);

    private static async Task<HolidaysDto> LoadAsync(KeptDbContext db, HolidayService holidays, int? year, DateOnly from, DateOnly to, bool fetchFailed, CancellationToken ct)
    {
        var people = await db.Users.AsNoTracking().Where(u => u.OrgId == db.CurrentOrgId).OrderBy(u => u.DisplayName)
            .Select(u => new { u.Id, u.DisplayName, u.Country, u.TimeZone }).ToListAsync(ct);
        var placed = people.Select(p => (Person: new HolidayPersonDto(p.Id, p.DisplayName), Country: HolidayService.CountryOf(p.Country, p.TimeZone))).ToList();
        var days = (await db.PublicHolidays.AsNoTracking().Where(h => h.Date >= from && h.Date <= to).OrderBy(h => h.Date).ToListAsync(ct)).ToLookup(h => h.Country);
        var covered = (await db.PublicHolidays.AsNoTracking().Where(h => !h.Manual).Select(h => h.Country).Distinct().ToListAsync(ct)).ToHashSet();
        var available = await holidays.AvailableAsync(ct);
        string NameOf(string code) => available.FirstOrDefault(c => c.Code == code)?.Name ?? code;

        var countries = placed.Where(p => p.Country is not null).GroupBy(p => p.Country!)
            .Select(g => new HolidayCountryDto(g.Key, NameOf(g.Key), [.. g.Select(p => p.Person)], [.. days[g.Key].Select(Dto)], covered.Contains(g.Key),
                RoutedHolidaySource.For(g.Key)))
            .OrderByDescending(c => c.People.Count).ThenBy(c => c.Name).ToList();
        return new HolidaysDto(year, from, to, countries, [.. placed.Where(p => p.Country is null).Select(p => p.Person)], available, fetchFailed);
    }
}
