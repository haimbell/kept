using Kept.Core.Integrations;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.Sync;

/// <summary>The CRM's clients into <see cref="CrmRecord"/>: replaced on each sync, owners matched to Kept users by email.</summary>
public sealed class CrmSync(KeptDbContext db, TimeProvider clock)
{
    public async Task SyncAsync(Connection connection, IClientDirectory source, ConnectorSession session, CancellationToken ct)
    {
        var directory = await source.ReadClientsAsync(session, ct);
        var now = clock.GetUtcNow();
        var orgId = db.CurrentOrgId;
        var users = await db.Users.AsNoTracking().Where(u => u.OrgId == orgId && u.Email != null).Select(u => new { u.Id, u.Email }).ToListAsync(ct);
        var userByEmail = users.ToDictionary(u => u.Email!.ToLowerInvariant(), u => u.Id);
        var ownerUser = directory.Owners
            .Where(o => userByEmail.ContainsKey(o.Email))
            .ToDictionary(o => o.ExternalId, o => userByEmail[o.Email]);
        var companies = directory.Clients.Where(c => c.Kind == CrmRecordKind.Company).ToDictionary(c => c.ExternalId);

        var existing = await db.CrmRecords.Where(r => r.ConnectionId == connection.Id).ToListAsync(ct);
        var byKey = existing.ToDictionary(r => (r.Kind, r.ExternalId));
        var seen = new HashSet<(CrmRecordKind, string)>();
        foreach (var c in directory.Clients)
        {
            var key = (c.Kind, c.ExternalId);
            if (!seen.Add(key))
            {
                continue;
            }

            if (!byKey.TryGetValue(key, out var r))
            {
                r = new CrmRecord { ConnectionId = connection.Id, Kind = c.Kind, ExternalId = c.ExternalId, Name = "" };
                db.CrmRecords.Add(r);
            }

            var company = c.CompanyExternalId is { } cid ? companies.GetValueOrDefault(cid) : null;
            var ownerExternal = c.OwnerExternalId ?? company?.OwnerExternalId;
            r.Name = c.Name.Length > 300 ? c.Name[..300] : c.Name;
            r.Domain = c.Domain?.ToLowerInvariant();
            r.Emails = [.. c.Emails.Select(e => e.ToLowerInvariant()).Distinct()];
            r.CompanyExternalId = c.CompanyExternalId;
            r.Tier = c.Tier;
            r.OwnerUserId = ownerExternal is not null && ownerUser.TryGetValue(ownerExternal, out var uid) ? uid : null;
            r.SyncedAt = now;
        }

        db.CrmRecords.RemoveRange(existing.Where(r => !seen.Contains((r.Kind, r.ExternalId))));
    }
}
