using System.Globalization;
using System.Security.Claims;
using Kept.Api.Member;
using Kept.Api.Platform;
using Kept.Core.Localisation;
using Kept.Core.People;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Setup;

/// <param name="Note">What it is for, so the block on the plan says something (optional).</param>
public sealed record RecurringRange(string Title, decimal MinHours, decimal MaxHours, string? Note = null);

/// <param name="Days">Working days, lowercase English ("sunday"…).</param>
/// <param name="Start">"09:00".</param>
public sealed record SetupWeekDto(string[] Days, string Start, string End, string TimeZone, string Language, RecurringRange[] Recurring);

/// <summary>What GET returns: the week, and whether the days and hours are still the default (nothing saved yet), so the
/// wizard can suggest working days from the person's time zone and locale instead.</summary>
public sealed record SetupWeekView(string[] Days, string Start, string End, string TimeZone, string Language, RecurringRange[] Recurring, bool IsDefault);

/// <summary>
/// Setup step 2, "Your week": the person's working days and hours, time zone, language and their main recurring work
/// with a rough weekly range. Saving again replaces the hours and adds recurring work not there yet.
/// </summary>
public sealed class SetupWeekModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/setup/week", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == me.Id);
            var saved = await db.WorkingHours.AsNoTracking().Where(h => h.UserId == me.Id).Select(h => h.Periods).SingleOrDefaultAsync();
            var periods = saved ?? WorkingPeriod.DefaultWeek();
            var recurring = await db.RecurringWork.AsNoTracking().Where(r => r.OwnerId == me.Id && r.Active).OrderBy(r => r.CreatedAt)
                .Select(r => new RecurringRange(r.Title, r.MinMinutes / 60m, r.MaxMinutes / 60m, r.Note)).ToListAsync();
            return new SetupWeekView(
                [.. periods.Select(p => p.Day).Distinct().OrderBy(d => d).Select(d => d.ToString().ToLowerInvariant())],
                (periods.Count > 0 ? periods.Min(p => p.Start) : new TimeOnly(9, 0)).ToString("HH:mm", CultureInfo.InvariantCulture),
                (periods.Count > 0 ? periods.Max(p => p.End) : new TimeOnly(17, 0)).ToString("HH:mm", CultureInfo.InvariantCulture),
                user.TimeZone, user.Language, [.. recurring], saved is null);
        }).RequireAuthorization();

        app.MapPut("/api/setup/week", async (SetupWeekDto request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db) =>
        {
            var errors = new Dictionary<string, string[]>();
            var days = new List<DayOfWeek>();
            foreach (var d in request.Days ?? [])
            {
                if (Enum.TryParse<DayOfWeek>(d, ignoreCase: true, out var day))
                {
                    days.Add(day);
                }
                else
                {
                    errors["days"] = ["Use weekday names."];
                }
            }

            if (days.Count == 0)
            {
                errors["days"] = ["Pick at least one working day."];
            }

            var okStart = TimeOnly.TryParse(request.Start, CultureInfo.InvariantCulture, out var start);
            var okEnd = TimeOnly.TryParse(request.End, CultureInfo.InvariantCulture, out var end);
            if (!okStart || !okEnd || end <= start)
            {
                errors["start"] = ["Give a start and an end, like 9:00 and 17:00."];
            }

            if (!TimeZoneInfo.TryFindSystemTimeZoneById(request.TimeZone ?? "", out _))
            {
                errors["timeZone"] = ["Must be an IANA time zone, e.g. Europe/Malta."];
            }

            if (!Languages.IsSupported(request.Language ?? ""))
            {
                errors["language"] = [$"Must be one of: {string.Join(", ", Languages.Supported)}."];
            }

            var recurring = request.Recurring ?? [];
            if (recurring.Length > 10 || recurring.Any(r => string.IsNullOrWhiteSpace(r.Title) || r.Title.Trim().Length > 200
                                                           || r.MinHours < 0 || r.MaxHours < r.MinHours || r.MaxHours > 60
                                                           || r.Note?.Trim().Length > ItemDetails.MaxNote))
            {
                errors["recurring"] = ["Up to 10, each with a name and a range from 0 to 60 hours, the first not above the second."];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var user = await db.Users.SingleAsync(u => u.Id == me.Id);
            user.TimeZone = request.TimeZone!;
            user.Language = request.Language!;

            var periods = days.Distinct().OrderBy(d => d).Select(d => new WorkingPeriod { Day = d, Start = start, End = end }).ToList();
            var hours = await db.WorkingHours.SingleOrDefaultAsync(h => h.UserId == me.Id);
            if (hours is null)
            {
                db.WorkingHours.Add(new WorkingHours { OrgId = me.OrgId, UserId = me.Id, Periods = periods });
            }
            else
            {
                hours.Periods = periods;
                hours.UpdatedAt = DateTimeOffset.UtcNow;
            }

            var existing = await db.RecurringWork.Where(r => r.OwnerId == me.Id && r.Active).ToListAsync();
            foreach (var r in recurring)
            {
                var title = r.Title.Trim();
                var min = (int)Math.Round(r.MinHours * 60);
                var max = (int)Math.Round(r.MaxHours * 60);
                var note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim();
                var row = existing.FirstOrDefault(x => string.Equals(x.Title, title, StringComparison.CurrentCultureIgnoreCase));
                if (row is null)
                {
                    db.RecurringWork.Add(new RecurringWork
                    {
                        OrgId = me.OrgId, OwnerId = me.Id, Title = title, Cadence = Cadence.Weekly,
                        MinMinutes = min, TargetMinutes = (min + max) / 2, MaxMinutes = max, Note = note,
                    });
                }
                else
                {
                    row.MinMinutes = min;
                    row.MaxMinutes = max;
                    row.TargetMinutes = (min + max) / 2;
                    // A blank note here leaves the one set on the plan alone.
                    row.Note = note ?? row.Note;
                }
            }

            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireAuthorization();
    }
}
