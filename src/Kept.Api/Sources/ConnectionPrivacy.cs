using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources;

/// <summary>
/// What a connection's Private switch means for work already in Kept: every task created from what it saw follows the
/// switch. A task only linked to it later (the same work found in two places) keeps what it was created as.
/// </summary>
public static class ConnectionPrivacy
{
    /// <summary>Whether the connection is a person's own Google account (the ones that carry a label and a Private switch).</summary>
    public static bool IsGoogleAccount(Connection c) => c.Scope == ConnectionScope.User && c.Provider is Providers.Gmail or Providers.GoogleCalendar;

    public static Task<int> ApplyAsync(KeptDbContext db, IReadOnlyCollection<Guid> connectionIds, bool isPrivate, CancellationToken ct) =>
        db.WorkItems
            .Where(w => w.Private != isPrivate && db.IncomingSignals.Any(s => s.WorkItemId == w.Id && s.Outcome == IntakeOutcome.Created
                && s.ConnectionId != null && connectionIds.Contains(s.ConnectionId.Value)))
            .ExecuteUpdateAsync(x => x.SetProperty(w => w.Private, isPrivate), ct);

    /// <summary>
    /// Each connection's label to show, for the person's Google accounts only when they have more than one (one account
    /// needs no "Work" on every chip).
    /// </summary>
    public static async Task<Dictionary<Guid, string>> LabelsAsync(KeptDbContext db, IReadOnlyCollection<Guid> connectionIds, CancellationToken ct)
    {
        if (connectionIds.Count == 0)
        {
            return [];
        }

        var rows = await db.Connections.AsNoTracking().Where(c => connectionIds.Contains(c.Id) && c.Label != null && c.UserId != null)
            .Select(c => new { c.Id, c.UserId, c.Label }).ToListAsync(ct);
        var owners = rows.Select(r => r.UserId!.Value).Distinct().ToList();
        var accounts = await db.Connections.AsNoTracking()
            .Where(c => c.UserId != null && owners.Contains(c.UserId.Value) && (c.Provider == Providers.Gmail || c.Provider == Providers.GoogleCalendar) && c.Status != ConnectionStatus.Disconnected)
            .Select(c => new { UserId = c.UserId!.Value, c.DisplayName, c.IsSample }).ToListAsync(ct);
        // The sample calendar and mailbox count as one account.
        var counts = accounts.GroupBy(c => c.UserId).ToDictionary(g => g.Key, g => g.Select(c => c.IsSample ? "" : c.DisplayName).Distinct().Count());
        return rows.Where(r => counts.GetValueOrDefault(r.UserId!.Value) > 1).ToDictionary(r => r.Id, r => r.Label!);
    }

    /// <summary>The account label of the connection each task came from, when the owner has several Google accounts.</summary>
    public static async Task<Dictionary<Guid, string>> TaskLabelsAsync(KeptDbContext db, IReadOnlyCollection<Guid> workItemIds, CancellationToken ct)
    {
        if (workItemIds.Count == 0)
        {
            return [];
        }

        var origins = await db.IncomingSignals.AsNoTracking()
            .Where(s => s.WorkItemId != null && workItemIds.Contains(s.WorkItemId.Value) && s.Outcome == IntakeOutcome.Created && s.ConnectionId != null)
            .Select(s => new { WorkItemId = s.WorkItemId!.Value, ConnectionId = s.ConnectionId!.Value }).ToListAsync(ct);
        var labels = await LabelsAsync(db, [.. origins.Select(o => o.ConnectionId).Distinct()], ct);
        return origins.Where(o => labels.ContainsKey(o.ConnectionId)).GroupBy(o => o.WorkItemId).ToDictionary(g => g.Key, g => labels[g.First().ConnectionId]);
    }

    /// <summary>Adds the account label to the chip that came from it: the email (or calendar) chip, else the link back.</summary>
    public static void Label(List<Kept.Api.Planning.SourceDto> chips, string? account)
    {
        if (account is null)
        {
            return;
        }

        var i = chips.FindIndex(c => c.Kind is "email" or "calendar");
        i = i >= 0 ? i : chips.FindIndex(c => c.Kind == "link");
        if (i >= 0)
        {
            chips[i] = chips[i] with { Account = account };
        }
    }
}
