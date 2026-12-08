using Kept.Core.Alerts;
using Kept.Core.Calendar;
using Kept.Core.People;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.Policies;

/// <summary>A response clock: whose working week it runs on.</summary>
public sealed record PolicyClockSpec(IReadOnlyCollection<WorkingPeriod> Periods, TimeZoneInfo Zone)
{
    public DateTimeOffset Add(DateTimeOffset start, int minutes) => WorkingClock.Add(start, minutes, Periods, Zone);

    public int Between(DateTimeOffset from, DateTimeOffset to) => WorkingClock.MinutesBetween(from, to, Periods, Zone);
}

/// <summary>People and clocks for policy work in the current org: eligibility, managers, working time, leave, alerts.</summary>
public sealed class PolicyPeople(KeptDbContext db)
{
    /// <summary>The owner's own working days and hours; unassigned work and business-day policies use the company's.</summary>
    public async Task<PolicyClockSpec> ClockAsync(ResponsePolicy policy, Guid? ownerId, CancellationToken ct)
    {
        var org = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == db.CurrentOrgId, ct);
        var business = org.Week();
        if (ownerId is not { } id || policy.Clock == PolicyClock.BusinessDays)
        {
            return new PolicyClockSpec(business, Zone(org.TimeZone));
        }

        var user = await db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => new { u.TimeZone }).SingleAsync(ct);
        var periods = await db.WorkingHours.AsNoTracking().Where(h => h.UserId == id).Select(h => h.Periods).SingleOrDefaultAsync(ct);
        return new PolicyClockSpec(periods ?? business, Zone(user.TimeZone));
    }

    /// <summary>Who may take the policy's work, in a stable order: its list, else its role, else every member.</summary>
    public async Task<List<KeptUser>> EligibleAsync(ResponsePolicy policy, CancellationToken ct)
    {
        var orgId = db.CurrentOrgId;
        var users = db.Users.AsNoTracking().Where(u => u.OrgId == orgId);
        if (policy.EligibleUserIds.Count > 0)
        {
            users = users.Where(u => policy.EligibleUserIds.Contains(u.Id));
        }
        else if (policy.Assignment == AssignmentStrategy.ByRole && !string.IsNullOrWhiteSpace(policy.EligibleRole))
        {
            users = users.Where(u => u.JobRole == policy.EligibleRole);
        }
        else
        {
            var memberRole = await db.Roles.Where(r => r.Name == Roles.Member).Select(r => r.Id).SingleOrDefaultAsync(ct);
            users = users.Where(u => db.UserRoles.Any(ur => ur.UserId == u.Id && ur.RoleId == memberRole));
        }

        return await users.OrderBy(u => u.Id).ToListAsync(ct);
    }

    /// <summary>The managers of these people's teams; the org's admins when they have none.</summary>
    public async Task<List<Guid>> ManagersOfAsync(IEnumerable<Guid> userIds, CancellationToken ct)
    {
        var ids = userIds.ToList();
        var managers = await db.Teams.AsNoTracking()
            .Where(t => t.ManagerId != null && t.Members.Any(m => ids.Contains(m.UserId)))
            .Select(t => t.ManagerId!.Value)
            .Distinct()
            .ToListAsync(ct);
        if (managers.Count > 0)
        {
            return managers;
        }

        var orgId = db.CurrentOrgId;
        var adminRole = await db.Roles.Where(r => r.Name == Roles.Admin).Select(r => r.Id).SingleOrDefaultAsync(ct);
        return await db.Users.Where(u => u.OrgId == orgId && db.UserRoles.Any(ur => ur.UserId == u.Id && ur.RoleId == adminRole)).Select(u => u.Id).ToListAsync(ct);
    }

    /// <summary>On leave, out or on a public holiday right now (time off covers this instant).</summary>
    public Task<bool> AwayAsync(Guid userId, DateTimeOffset at, CancellationToken ct) =>
        db.CalendarEvents.AnyAsync(e => e.UserId == userId && (e.Kind == CalendarEventKind.Leave || e.Kind == CalendarEventKind.Holiday) && e.Start <= at && e.End > at, ct);

    /// <summary>Adds an alert unless this person already has one for the same task, kind and step.</summary>
    public async Task AlertAsync(Guid userId, AlertKind kind, AlertLevel level, Guid? workItemId, Guid? triggerId, string text, string? step = null,
        DateTimeOffset? slotStart = null, DateTimeOffset? slotEnd = null, DateTimeOffset? dueAt = null, CancellationToken ct = default)
    {
        var exists = db.Alerts.Local.Any(a => a.UserId == userId && a.WorkItemId == workItemId && a.Kind == kind && a.Step == step)
                     || await db.Alerts.AnyAsync(a => a.UserId == userId && a.WorkItemId == workItemId && a.Kind == kind && a.Step == step, ct);
        if (!exists && workItemId is { } itemId
            && (db.WorkItems.Local.FirstOrDefault(w => w.Id == itemId) is { } local
                ? local.Private && local.OwnerId != userId
                : await db.WorkItems.AnyAsync(w => w.Id == itemId && w.Private && w.OwnerId != userId, ct)))
        {
            // Someone else's private task: never its title.
            text = WorkItem.PrivateTitle;
        }

        if (!exists)
        {
            db.Alerts.Add(new Alert
            {
                UserId = userId, Kind = kind, Level = level, WorkItemId = workItemId, TriggerEventId = triggerId,
                Text = text.Length > 500 ? text[..500] : text, Step = step, SlotStart = slotStart, SlotEnd = slotEnd, DueAt = dueAt,
            });
        }
    }

    public static TimeZoneInfo Zone(string id) => TimeZoneInfo.TryFindSystemTimeZoneById(id, out var z) ? z : TimeZoneInfo.Utc;
}
