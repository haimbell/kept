using Kept.Api.Intake;
using Kept.Api.Sources;
using Kept.Api.Sources.Policies;
using Kept.Api.Sources.Sync;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.People;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sample;

/// <summary>
/// One sync of a sample connection, called by <c>SyncService</c> under the connection's lease in place of the
/// provider's own client: the sample connector for its provider is handed to the same sync the real one uses.
/// </summary>
public sealed class SampleSync(KeptDbContext db, CalendarSync calendar, MailboxSync mailbox, CrmSync crm, SignalSync signals, TimeProvider clock)
{
    public async Task SyncAsync(Connection connection, ConnectorSession session, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (connection.Provider == Providers.Twenty)
        {
            await crm.SyncAsync(connection, new SampleCrm(await OwnersAsync(ct)), session, ct);
            return;
        }

        var person = await PersonAsync(connection.UserId ?? throw new InvalidOperationException("A sample source belongs to a person."), ct);
        person = person with { Since = SampleDay.LatestWorkingDay(person, connection.ConnectedAt) };
        switch (connection.Provider)
        {
            case Providers.GoogleCalendar:
                await calendar.SyncAsync(connection, new SampleCalendar(person, now), session, ct);
                break;
            case Providers.Gmail:
                await mailbox.SyncAsync(connection, new SampleMailbox(person, now), session, person.Email, ct);
                break;
            case SignalProviders.Slack or SignalProviders.GitHub:
                await signals.SyncAsync(connection, new SampleSignals(connection.Provider, person), session, ct);
                break;
        }
    }

    /// <summary>The person, their zone and their working week (the company's until they set their own).</summary>
    public async Task<SamplePerson> PersonAsync(Guid userId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.Email, u.DisplayName, u.TimeZone }).SingleAsync(ct);
        var periods = await db.WorkingHours.AsNoTracking().Where(h => h.UserId == userId).Select(h => h.Periods).SingleOrDefaultAsync(ct);
        if (periods is not { Count: > 0 })
        {
            var org = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == db.CurrentOrgId, ct);
            periods = org.Week();
        }

        var email = (user.Email ?? $"{userId:N}@{SampleCast.TeamDomain}").ToLowerInvariant();
        var first = user.DisplayName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? email[..email.IndexOf('@')];
        return new SamplePerson(userId, email, first, PolicyPeople.Zone(user.TimeZone), periods);
    }

    /// <summary>Who owns the sample clients: everyone trying sample data, first to start first.</summary>
    private async Task<List<string>> OwnersAsync(CancellationToken ct)
    {
        var ids = await db.Connections.AsNoTracking()
            .Where(c => c.IsSample && c.Scope == ConnectionScope.User && c.UserId != null)
            .GroupBy(c => c.UserId!.Value).Select(g => new { Id = g.Key, First = g.Min(c => c.ConnectedAt) })
            .OrderBy(x => x.First).Select(x => x.Id).ToListAsync(ct);
        var emails = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.Email != null).Select(u => new { u.Id, u.Email }).ToListAsync(ct);
        return [.. ids.Select(id => emails.FirstOrDefault(e => e.Id == id)?.Email).OfType<string>()];
    }
}
