using Kept.Api.Live;
using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.People;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Member;

/// <summary>
/// One of your own constants. Deliberately no timestamps: nobody can tell when it was set or changed.
/// <see cref="SkippedOn"/> is the one day you skip it, today or later (an earlier one is no longer reported);
/// <see cref="Moved"/> the days, today or later, it sits somewhere else.
/// </summary>
public sealed record ConstantDto(Guid Id, string Name, IReadOnlyList<DayOfWeek> Days, int DurationMinutes, TimeOnly? WindowStart, TimeOnly? WindowEnd, ConstantVisibility ManagerSees, DateOnly? SkippedOn, IReadOnlyList<ConstantDayDto> Moved,
    string? Note = null, string? Link = null);

/// <summary>One day a constant sits somewhere else: from Start, for DurationMinutes.</summary>
public sealed record ConstantDayDto(DateOnly Date, TimeOnly Start, int DurationMinutes);

/// <summary>The day to skip a constant on.</summary>
public sealed record SkipRequest(DateOnly Date);

/// <summary>Where a constant sits on one day.</summary>
public sealed record ConstantDayRequest(TimeOnly Start, int DurationMinutes);

/// <summary>A known constant a manager set for one of your teams.</summary>
public sealed record TeamConstantDto(Guid Id, string Name, IReadOnlyList<DayOfWeek> Days, int DurationMinutes, TimeOnly? WindowStart, TimeOnly? WindowEnd, string Team, string? SetBy,
    string? Note = null, string? Link = null);

public sealed record ConstantsDto(IReadOnlyList<ConstantDto> Mine, IReadOnlyList<TeamConstantDto> Team);

public sealed record ConstantFields(string Name, DayOfWeek[] Days, int DurationMinutes, TimeOnly? WindowStart = null, TimeOnly? WindowEnd = null, ConstantVisibility ManagerSees = ConstantVisibility.Unnamed);

/// <summary>
/// /api/constants: the signed-in person's own constants (owner only, for everyone including managers and admins)
/// plus the known constants set for their teams. There is no way to read someone else's constants here; manager
/// views get only "constant" or busy room from the plan, as <see cref="Constant.ManagerSees"/> allows.
/// Changing a constant writes no PlanEvent and does not replan on the spot, so nothing records the moment.
/// POST/DELETE /{id}/skip skip one of your own constants for one day ("not today") or undo it; the next read of
/// the day replans around it. PUT/DELETE /{id}/days/{date} move it on one day only (a drag on the calendar: "lunch at
/// 13:30 on Tuesday") or put it back; moving it every day is a plain PUT of its window. Days before today are dropped
/// on every change, so nothing keeps where a constant used to be.
/// </summary>
public sealed class ConstantsModule : IEndpointModule
{
    /// <summary>How far ahead a day can be skipped: this week and next, which is what Today and Week show.</summary>
    private const int SkipDaysAhead = 14;

    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/constants").RequireAuthorization();

        group.MapGet("/", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var today = me.Today(clock);
            var mine = await db.Constants.AsNoTracking().Where(c => c.OwnerId == me.Id).OrderBy(c => c.Name).ToListAsync(ct);
            var teams = await db.TeamMembers.Where(m => m.UserId == me.Id)
                .Join(db.Teams, m => m.TeamId, t => t.Id, (m, t) => new { t.Id, t.Name, t.ManagerId })
                .ToListAsync(ct);
            var teamIds = teams.Select(t => t.Id).ToList();
            var teamConstants = await db.Constants.AsNoTracking().Where(c => c.TeamId != null && teamIds.Contains(c.TeamId.Value)).OrderBy(c => c.Name).ToListAsync(ct);
            var managerIds = teams.Where(t => t.ManagerId != null).Select(t => t.ManagerId!.Value).ToList();
            var managers = await db.Users.Where(u => managerIds.Contains(u.Id) && u.OrgId == me.OrgId).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
            return Results.Ok(new ConstantsDto(
                [.. mine.Select(c => Dto(c, today))],
                [.. teamConstants.Select(c =>
                {
                    var team = teams.First(t => t.Id == c.TeamId);
                    return new TeamConstantDto(c.Id, c.Name, c.Days, c.DurationMinutes, c.WindowStart, c.WindowEnd, team.Name,
                        team.ManagerId is { } m ? managers.GetValueOrDefault(m) : null, c.Note, c.Link);
                })]));
        });

        group.MapPost("/", async (ConstantFields request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (Validate(request) is { Count: > 0 } errors)
            {
                return Results.ValidationProblem(errors);
            }

            var me = await Actor.LoadAsync(principal, users, db);
            if (await db.Constants.CountAsync(c => c.OwnerId == me.Id, ct) >= 30)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Up to 30 constants."] });
            }

            var constant = new Constant { OrgId = me.OrgId, OwnerId = me.Id, Name = "" };
            Apply(constant, request);
            db.Constants.Add(constant);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/constants/{constant.Id}", Dto(constant, me.Today(clock)));
        });

        group.MapPut("/{id:guid}", async (Guid id, ConstantFields request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (Validate(request) is { Count: > 0 } errors)
            {
                return Results.ValidationProblem(errors);
            }

            var me = await Actor.LoadAsync(principal, users, db);
            // Owner only: someone else's constant is simply not found, managers and admins included.
            var constant = await db.Constants.SingleOrDefaultAsync(c => c.Id == id && c.OwnerId == me.Id, ct);
            if (constant is null)
            {
                return Results.NotFound();
            }

            Apply(constant, request);
            constant.PruneOverrides(me.Today(clock));
            await db.SaveChangesAsync(ct);
            return Results.Ok(Dto(constant, me.Today(clock)));
        });

        // Move your own constant on one day: a fixed start and length for that date. A new move that day replaces the old.
        group.MapPut("/{id:guid}/days/{date}", async (Guid id, DateOnly date, ConstantDayRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var today = me.Today(clock);
            var constant = await db.Constants.SingleOrDefaultAsync(c => c.Id == id && c.OwnerId == me.Id, ct);
            if (constant is null)
            {
                return Results.NotFound();
            }

            var errors = new Dictionary<string, string[]>();
            if (date < today || date > today.AddDays(Constant.OverrideDaysAhead))
            {
                errors["date"] = ["Move it today or on a day in the next two weeks."];
            }
            else if (!constant.Days.Contains(date.DayOfWeek))
            {
                errors["date"] = ["It isn't kept on that day."];
            }

            if (request.DurationMinutes is < 5 or > Constant.MaxDurationMinutes)
            {
                errors["durationMinutes"] = ["Keep between 5 minutes and 8 hours."];
            }
            else if (request.Start.ToTimeSpan().TotalMinutes + request.DurationMinutes > 24 * 60)
            {
                errors["start"] = ["It has to end the same day."];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            constant.PruneOverrides(today);
            constant.Overrides.RemoveAll(o => o.Date == date);
            constant.Overrides.Add(new ConstantOverride { Date = date, Start = request.Start, DurationMinutes = request.DurationMinutes });
            await db.SaveChangesAsync(ct);
            return Results.Ok(Dto(constant, today));
        });

        group.MapDelete("/{id:guid}/days/{date}", async (Guid id, DateOnly date, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var constant = await db.Constants.SingleOrDefaultAsync(c => c.Id == id && c.OwnerId == me.Id, ct);
            if (constant is null)
            {
                return Results.NotFound();
            }

            constant.PruneOverrides(me.Today(clock));
            constant.Overrides.RemoveAll(o => o.Date == date);
            await db.SaveChangesAsync(ct);
            return Results.Ok(Dto(constant, me.Today(clock)));
        });

        // What it is for: a short note and a link. Its own call, so editing the time never clears them.
        group.MapPut("/{id:guid}/details", async (Guid id, ItemDetailsRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (ItemDetails.Validate(request) is { Count: > 0 } errors)
            {
                return Results.ValidationProblem(errors);
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var constant = await db.Constants.SingleOrDefaultAsync(c => c.Id == id && c.OwnerId == me.Id, ct);
            if (constant is null)
            {
                return Results.NotFound();
            }

            (constant.Note, constant.Link) = ItemDetails.Clean(request);
            await db.SaveChangesAsync(ct);
            return Results.Ok(Dto(constant, me.Today(clock)));
        });

        // Skip one day of your own constant. One date per constant: a new skip replaces the old one.
        group.MapPost("/{id:guid}/skip", async (Guid id, SkipRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var today = me.Today(clock);
            if (request.Date < today || request.Date > today.AddDays(SkipDaysAhead))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["date"] = ["Skip today or a day in the next two weeks."] });
            }

            var constant = await db.Constants.SingleOrDefaultAsync(c => c.Id == id && c.OwnerId == me.Id, ct);
            if (constant is null)
            {
                return Results.NotFound();
            }

            constant.SkippedOn = request.Date;
            constant.PruneOverrides(today);
            await db.SaveChangesAsync(ct);
            return Results.Ok(Dto(constant, today));
        });

        group.MapDelete("/{id:guid}/skip", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var constant = await db.Constants.SingleOrDefaultAsync(c => c.Id == id && c.OwnerId == me.Id, ct);
            if (constant is null)
            {
                return Results.NotFound();
            }

            constant.SkippedOn = null;
            await db.SaveChangesAsync(ct);
            return Results.Ok(Dto(constant, me.Today(clock)));
        });

        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, ILiveNotifier live, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var deleted = await db.Constants.Where(c => c.Id == id && c.OwnerId == me.Id).ExecuteDeleteAsync(ct);
            if (deleted > 0) live.Changed(me.OrgId, LiveTopics.Plan, me.Id);
            return deleted == 0 ? Results.NotFound() : Results.NoContent();
        });
    }

    internal static ConstantDto Dto(Constant c, DateOnly today) =>
        new(c.Id, c.Name, c.Days, c.DurationMinutes, c.WindowStart, c.WindowEnd, c.ManagerSees, c.SkippedOn >= today ? c.SkippedOn : null,
            [.. c.Overrides.Where(o => o.Date >= today).OrderBy(o => o.Date).Select(o => new ConstantDayDto(o.Date, o.Start, o.DurationMinutes))], c.Note, c.Link);

    private static void Apply(Constant c, ConstantFields f)
    {
        c.Name = f.Name.Trim();
        c.Days = [.. f.Days.Distinct().Order()];
        c.DurationMinutes = f.DurationMinutes;
        c.WindowStart = f.WindowStart;
        c.WindowEnd = f.WindowEnd;
        c.ManagerSees = f.ManagerSees;
    }

    internal static Dictionary<string, string[]> Validate(ConstantFields f)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(f.Name) || f.Name.Trim().Length > 80)
        {
            errors["name"] = ["Give it a name of up to 80 characters."];
        }

        if (f.Days is not { Length: > 0 } || f.Days.Any(d => !Enum.IsDefined(d)))
        {
            errors["days"] = ["Pick at least one day."];
        }

        if (f.DurationMinutes is < 5 or > Constant.MaxDurationMinutes)
        {
            errors["durationMinutes"] = ["Keep between 5 minutes and 8 hours."];
        }

        if ((f.WindowStart is null) != (f.WindowEnd is null))
        {
            errors["windowStart"] = ["Give both ends of the window, or neither."];
        }
        else if (f.WindowStart is { } start && f.WindowEnd is { } end && (end <= start || (end - start).TotalMinutes < f.DurationMinutes))
        {
            errors["windowEnd"] = ["The window must end after it starts and be at least as long as the room kept."];
        }

        if (!Enum.IsDefined(f.ManagerSees))
        {
            errors["managerSees"] = ["Pick what your manager sees."];
        }

        return errors;
    }
}
