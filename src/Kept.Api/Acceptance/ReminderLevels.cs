using Kept.Core.Notifications;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Acceptance;

/// <summary>The org's reminder levels (Gentle, Firm, Relentless until an admin changes them) and whose is whose.</summary>
public static class ReminderLevels
{
    /// <summary>The org's levels, oldest first; the shipped ones are added the first time anyone asks.</summary>
    public static async Task<List<ReminderLevel>> AllAsync(KeptDbContext db, CancellationToken ct)
    {
        var levels = await db.ReminderLevels.OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).ToListAsync(ct);
        if (levels.Count > 0)
        {
            return levels;
        }

        var shipped = ReminderLevel.Shipped(db.CurrentOrgId!.Value, DateTimeOffset.UtcNow);
        db.ReminderLevels.AddRange(shipped);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Someone else added them at the same moment (the unique default per org): theirs stand.
            foreach (var l in shipped)
            {
                db.Entry(l).State = EntityState.Detached;
            }
        }

        return await db.ReminderLevels.OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).ToListAsync(ct);
    }

    /// <summary>The person's level: the one their manager set, else the org's default.</summary>
    public static async Task<ReminderLevel> ForAsync(KeptDbContext db, Guid userId, CancellationToken ct)
    {
        var levels = await AllAsync(db, ct);
        var assigned = await db.ReminderAssignments.AsNoTracking().Where(a => a.UserId == userId).Select(a => (Guid?)a.LevelId).SingleOrDefaultAsync(ct);
        return levels.FirstOrDefault(l => l.Id == assigned) ?? levels.FirstOrDefault(l => l.IsDefault) ?? levels[0];
    }
}
