using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Api.Teams;
using Kept.Core.Notifications;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Acceptance;

/// <param name="Key">"gentle", "firm" or "relentless" for a shipped level (its name is translated when <paramref name="Name"/> is null).</param>
/// <param name="People">How many people have it set (the default's count leaves out everyone who simply inherits it).</param>
public sealed record ReminderLevelDto(Guid Id, string? Key, string? Name, int IntervalMinutes, bool AtBlockEnd, bool BySlack, bool IsDefault, int People);

public sealed record ReminderLevelRequest(string? Name, int IntervalMinutes, bool AtBlockEnd, bool BySlack, bool IsDefault = false);

/// <param name="LevelId">The level set for them, or null when they follow the org's default.</param>
public sealed record PersonReminderLevelDto(Guid UserId, Guid? LevelId, Guid EffectiveLevelId);

public sealed record PersonReminderLevelRequest(Guid? LevelId);

/// <summary>
/// Reminder levels: how persistently Kept reminds people about tasks waiting for their reply. Managers and admins
/// read them (GET /api/reminder-levels); admins add, edit and delete them and pick the org's default (Admin settings);
/// a manager sets the level of someone on their team (GET/PUT /api/people/{id}/reminder-level), an admin anyone's.
/// A person sees their own level read-only in My settings → Notifications (GET /api/notifications), never what their
/// manager tracks on Team.
/// </summary>
public sealed class ReminderLevelsModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var levels = app.MapGroup("/api/reminder-levels").RequireAuthorization();

        levels.MapGet("/", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            return me.IsManager ? Results.Ok(await ListAsync(db, ct)) : Results.Forbid();
        });

        levels.MapPost("/", async (ReminderLevelRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsAdmin)
            {
                return Results.Forbid();
            }

            var all = await ReminderLevels.AllAsync(db, ct);
            if (Validate(request, all, null, requireName: true) is { } errors)
            {
                return Results.ValidationProblem(errors);
            }

            var level = new ReminderLevel { OrgId = me.OrgId, CreatedAt = DateTimeOffset.UtcNow };
            Apply(level, request);
            db.ReminderLevels.Add(level);
            await SetDefaultAsync(db, all, level, request.IsDefault, ct);
            return Results.Ok((await ListAsync(db, ct)).Single(l => l.Id == level.Id));
        });

        levels.MapPut("/{id:guid}", async (Guid id, ReminderLevelRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsAdmin)
            {
                return Results.Forbid();
            }

            var all = await ReminderLevels.AllAsync(db, ct);
            var level = all.SingleOrDefault(l => l.Id == id);
            if (level is null)
            {
                return Results.NotFound();
            }

            // A shipped level may keep its translated name; one an admin added needs a name.
            if (Validate(request, all, id, requireName: level.Key is null) is { } errors)
            {
                return Results.ValidationProblem(errors);
            }

            if (level.IsDefault && !request.IsDefault)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["isDefault"] = ["Pick another level as the default instead."] });
            }

            Apply(level, request);
            await SetDefaultAsync(db, all, level, request.IsDefault, ct);
            return Results.Ok((await ListAsync(db, ct)).Single(l => l.Id == id));
        });

        levels.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsAdmin)
            {
                return Results.Forbid();
            }

            var all = await ReminderLevels.AllAsync(db, ct);
            var level = all.SingleOrDefault(l => l.Id == id);
            if (level is null)
            {
                return Results.NotFound();
            }

            if (level.IsDefault)
            {
                // There is always a default (and so always a level).
                return Results.Conflict(new { code = "default" });
            }

            // People on it go back to the default (the assignment cascades).
            db.ReminderLevels.Remove(level);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        app.MapGet("/api/people/{userId:guid}/reminder-level", async (Guid userId, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!await CanSetAsync(me, db, userId, ct))
            {
                return Results.NotFound();
            }

            return Results.Ok(await PersonAsync(db, userId, ct));
        }).RequireAuthorization();

        app.MapPut("/api/people/{userId:guid}/reminder-level", async (Guid userId, PersonReminderLevelRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users,
            KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!await CanSetAsync(me, db, userId, ct))
            {
                return Results.NotFound();
            }

            var all = await ReminderLevels.AllAsync(db, ct);
            if (request.LevelId is { } wanted && all.All(l => l.Id != wanted))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["levelId"] = ["Pick one of the organisation's levels."] });
            }

            var row = await db.ReminderAssignments.SingleOrDefaultAsync(a => a.UserId == userId, ct);
            if (request.LevelId is not { } levelId)
            {
                if (row is not null)
                {
                    db.ReminderAssignments.Remove(row);
                }
            }
            else if (row is null)
            {
                db.ReminderAssignments.Add(new ReminderAssignment { OrgId = me.OrgId, UserId = userId, LevelId = levelId, SetById = me.Id });
            }
            else
            {
                row.LevelId = levelId;
                row.SetById = me.Id;
                row.SetAt = DateTimeOffset.UtcNow;
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(await PersonAsync(db, userId, ct));
        }).RequireAuthorization();
    }

    /// <summary>An admin sets anyone's level; a manager the people on their teams, never their own.</summary>
    internal static async Task<bool> CanSetAsync(Actor me, KeptDbContext db, Guid userId, CancellationToken ct) =>
        me.IsManager && (me.IsAdmin || userId != me.Id) && await db.Users.AnyAsync(u => u.Id == userId && u.OrgId == me.OrgId, ct)
        && await me.ManagedPeople(db).AnyAsync(id => id == userId, ct);

    internal static async Task<List<ReminderLevelDto>> ListAsync(KeptDbContext db, CancellationToken ct)
    {
        var all = await ReminderLevels.AllAsync(db, ct);
        var counts = await db.ReminderAssignments.AsNoTracking().GroupBy(a => a.LevelId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return [.. all.Select(l => new ReminderLevelDto(l.Id, l.Key, l.Name, l.IntervalMinutes, l.AtBlockEnd, l.BySlack, l.IsDefault, counts.GetValueOrDefault(l.Id)))];
    }

    private static async Task<PersonReminderLevelDto> PersonAsync(KeptDbContext db, Guid userId, CancellationToken ct)
    {
        var set = await db.ReminderAssignments.AsNoTracking().Where(a => a.UserId == userId).Select(a => (Guid?)a.LevelId).SingleOrDefaultAsync(ct);
        return new PersonReminderLevelDto(userId, set, (await ReminderLevels.ForAsync(db, userId, ct)).Id);
    }

    private static Dictionary<string, string[]>? Validate(ReminderLevelRequest request, List<ReminderLevel> all, Guid? self, bool requireName)
    {
        var errors = new Dictionary<string, string[]>();
        var name = request.Name?.Trim() ?? "";
        if ((requireName && name.Length == 0) || name.Length > ReminderLevel.MaxNameLength)
        {
            errors["name"] = [$"Give it a name, up to {ReminderLevel.MaxNameLength} characters."];
        }
        else if (name.Length > 0 && all.Any(l => l.Id != self && string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            errors["name"] = ["A level with that name exists."];
        }

        if (request.IntervalMinutes is < ReminderLevel.MinIntervalMinutes or > ReminderLevel.MaxIntervalMinutes)
        {
            errors["intervalMinutes"] = [$"Remind every {ReminderLevel.MinIntervalMinutes} minutes at most often, and at least once a week."];
        }

        return errors.Count > 0 ? errors : null;
    }

    private static void Apply(ReminderLevel level, ReminderLevelRequest request)
    {
        var name = request.Name?.Trim();
        level.Name = string.IsNullOrEmpty(name) ? null : name;
        level.IntervalMinutes = request.IntervalMinutes;
        level.AtBlockEnd = request.AtBlockEnd;
        level.BySlack = request.BySlack;
    }

    /// <summary>Saves; when the level becomes the default, the old default stops being one first (one default per org).</summary>
    private static async Task SetDefaultAsync(KeptDbContext db, List<ReminderLevel> all, ReminderLevel level, bool makeDefault, CancellationToken ct)
    {
        if (!makeDefault || level.IsDefault)
        {
            await db.SaveChangesAsync(ct);
            return;
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var other in all.Where(l => l.IsDefault && l.Id != level.Id))
        {
            other.IsDefault = false;
        }

        await db.SaveChangesAsync(ct);
        level.IsDefault = true;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
