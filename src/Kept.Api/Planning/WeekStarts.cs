using Kept.Core.Scheduling;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Planning;

/// <summary>
/// The day a person's weeks start on: their own choice, for someone working where the week starts on another day,
/// or else their organisation's. Plans, Week mode, the Team grid and weekly load all run on it.
/// </summary>
public static class WeekStarts
{
    public static async Task<DayOfWeek> FirstDayAsync(this KeptDbContext db, Guid userId, CancellationToken ct = default)
    {
        var row = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Join(db.Organisations.AsNoTracking(), u => u.OrgId, o => o.Id, (u, o) => new { u.WeekStartsOn, Org = o })
            .SingleAsync(ct);
        return row.WeekStartsOn ?? row.Org.FirstDay();
    }

    /// <summary>The start of the person's week containing <paramref name="date"/>.</summary>
    public static async Task<DateOnly> WeekStartAsync(this KeptDbContext db, Guid userId, DateOnly date, CancellationToken ct = default) =>
        PlanningCalendar.WeekStart(date, await db.FirstDayAsync(userId, ct));
}
