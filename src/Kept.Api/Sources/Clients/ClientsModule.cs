using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Api.Sources.Policies;
using Kept.Api.Sources.Sync;
using Kept.Core.Integrations;
using Kept.Core.Policies;
using Kept.Core.Security;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.Clients;

public sealed record ClientRowDto(
    string Id,
    string Name,
    IReadOnlyList<string> Domains,
    Guid? OwnerId,
    string? OwnerName,
    int Contacts,
    int Threads,
    string? Tier,
    TierSource Source,
    string? KeptTier,
    string? CrmTier,
    string? RuleTier);

/// <summary>The CRM behind the list, synced in the background. <c>LastSyncedAt</c> null: the first sync hasn't finished yet.</summary>
/// <param name="TierField">The field tiers are read from; null when the CRM has none (tiers are then optional, set in Kept).</param>
/// <param name="TierFieldDetected">True when Kept found <paramref name="TierField"/> itself rather than an admin naming it.</param>
/// <param name="LastError">Why the last background sync failed, if it did.</param>
public sealed record ClientsCrmDto(
    bool Connected,
    Guid? ConnectionId,
    string? Provider,
    string? TierField,
    DateTimeOffset? LastSyncedAt,
    int Companies,
    bool TierFieldDetected = false,
    string? LastError = null);

public sealed record ClientsPageDto(
    ClientsCrmDto Crm,
    int Total,
    int Page,
    int PageSize,
    IReadOnlyList<ClientRowDto> Items,
    IReadOnlyDictionary<string, int> TierCounts,
    int Untiered);

public sealed record SuggestedClientDto(string Id, string Name, int Contacts, int Threads, string? Tier);

/// <summary>"Suggested Key: the clients with the most email threads lately, then the most contacts."</summary>
public sealed record ClientSuggestionDto(string? Tier, int Days, IReadOnlyList<SuggestedClientDto> Items);

public sealed record ClientTierPick(string? Tier);

public sealed record BulkClientTierPick(IReadOnlyList<string>? CompanyIds, string? Tier);

public sealed record TierDto(Guid Id, string Name, string Colour, int Position, int Picks, int Rules, int Policies, int Crm)
{
    public bool InUse => Picks + Rules + Policies + Crm > 0;
}

public sealed record TierInput(string? Name, string? Colour);

/// <summary>
/// Clients: <c>/api/clients</c>, admin only. The companies the background CRM sync keeps (a small local cache, so
/// ranking never waits on the CRM) with their tier and where it came from, the per-company pick (kept in Kept; the CRM
/// is never written), the tier list, and "sync now". Tiers are optional: with no CRM tier field, clients are untiered.
/// </summary>
public sealed class ClientsModule : IEndpointModule
{
    public const int DefaultPageSize = 25;
    public const int MaxBulk = 500;
    public const int SuggestionSize = 10;
    public const int SuggestionDays = 90;

    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/clients").RequireAuthorization();

        group.MapGet("/", async (string? search, string? tier, int? page, int? pageSize, bool? untieredFirst, ClaimsPrincipal p, UserManager<KeptUser> users,
            KeptDbContext db, ClientResolver resolver, ISecretProtector protector, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            await ClientTierCatalog.ListAsync(db, ct);
            var crm = await CrmAsync(db, protector, ct);
            var rows = await RowsAsync(db, resolver, clock, ct);

            var counts = rows.Where(r => r.Tier is not null).GroupBy(r => r.Tier!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count());
            var untiered = rows.Count(r => r.Tier is null);

            IEnumerable<ClientRowDto> filtered = rows;
            var q = search?.Trim();
            if (!string.IsNullOrEmpty(q))
            {
                filtered = filtered.Where(r => r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Domains.Any(d => d.Contains(q, StringComparison.OrdinalIgnoreCase))
                    || (r.OwnerName?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false));
            }

            if (!string.IsNullOrWhiteSpace(tier))
            {
                // "any": the exceptions, every client with a tier from any source; "none": the rest.
                filtered = tier switch
                {
                    "none" => filtered.Where(r => r.Tier is null),
                    "any" => filtered.Where(r => r.Tier is not null),
                    _ => filtered.Where(r => r.Tier is not null && ClientTierCatalog.Same(r.Tier, tier)),
                };
            }

            var ordered = (untieredFirst ?? false ? filtered.OrderBy(r => r.Tier is null ? 0 : 1) : filtered.OrderBy(_ => 0))
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
            var size = Math.Clamp(pageSize ?? DefaultPageSize, 1, 100);
            var pages = Math.Max(1, (ordered.Count + size - 1) / size);
            var current = Math.Clamp(page ?? 1, 1, pages);
            var items = ordered.Skip((current - 1) * size).Take(size).ToList();
            return Results.Ok(new ClientsPageDto(crm, ordered.Count, current, size, items, counts, untiered));
        });

        group.MapGet("/suggestion", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, ClientResolver resolver, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            var top = (await ClientTierCatalog.ListAsync(db, ct)).FirstOrDefault()?.Name;
            var rows = await RowsAsync(db, resolver, clock, ct);
            var items = rows
                .Where(r => r.KeptTier is null && (r.Tier is null || top is null || !ClientTierCatalog.Same(r.Tier, top)) && r.Contacts + r.Threads > 0)
                .OrderByDescending(r => r.Threads).ThenByDescending(r => r.Contacts).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                .Take(SuggestionSize)
                .Select(r => new SuggestedClientDto(r.Id, r.Name, r.Contacts, r.Threads, r.Tier)).ToList();
            return Results.Ok(new ClientSuggestionDto(top, SuggestionDays, items));
        });

        group.MapPut("/{companyId}/tier", async (string companyId, ClientTierPick input, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db,
            ClientResolver resolver, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            if (!await db.CrmRecords.AnyAsync(r => r.Kind == CrmRecordKind.Company && r.ExternalId == companyId, ct)) return Results.NotFound();
            var (name, errors) = await TierNameAsync(db, input.Tier, ct);
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            await PickAsync(db, [companyId], name, me.Id, clock.GetUtcNow(), ct);
            var row = (await RowsAsync(db, resolver, clock, ct)).Single(r => r.Id == companyId);
            return Results.Ok(row);
        });

        group.MapPost("/tier", async (BulkClientTierPick input, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            var ids = (input.CompanyIds ?? []).Where(i => !string.IsNullOrWhiteSpace(i)).Distinct().ToList();
            var (name, errors) = await TierNameAsync(db, input.Tier, ct);
            if (ids.Count is 0 or > MaxBulk) errors["companyIds"] = [$"Choose between 1 and {MaxBulk} clients."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            var known = await db.CrmRecords.Where(r => r.Kind == CrmRecordKind.Company && ids.Contains(r.ExternalId)).Select(r => r.ExternalId).Distinct().ToListAsync(ct);
            await PickAsync(db, known, name, me.Id, clock.GetUtcNow(), ct);
            return Results.Ok(new { updated = known.Count, tier = name });
        });

        group.MapPost("/refresh", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, SyncService sync, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            var connection = await TwentyAsync(db, ct);
            if (connection is null) return Results.NotFound();
            var result = await sync.RunNowAsync(JobLease.SyncKey(connection.Id), ct);
            return result.Ran ? Results.Ok(new { error = result.Error }) : Results.Conflict(new { error = "busy" });
        });

        MapTiers(group.MapGroup("/tiers"));
    }

    private static void MapTiers(RouteGroupBuilder tiers)
    {
        tiers.MapGet("/", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsManager) return Results.Forbid();
            return Results.Ok(await TierDtosAsync(db, ct));
        });

        tiers.MapPost("/", async (TierInput input, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            var all = await ClientTierCatalog.ListAsync(db, ct);
            var (name, colour, errors) = ValidateTier(input, null, all, requireName: true);
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            var tier = new ClientTier { Name = name!, Colour = colour ?? ClientTierColours.Violet, Position = all.Count == 0 ? 0 : all.Max(t => t.Position) + 1 };
            db.ClientTiers.Add(tier);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/clients/tiers/{tier.Id}", (await TierDtosAsync(db, ct)).Single(t => t.Id == tier.Id));
        });

        tiers.MapPut("/{id:guid}", async (Guid id, TierInput input, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, ISecretProtector protector, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            var all = await ClientTierCatalog.ListAsync(db, ct);
            var tier = all.FirstOrDefault(t => t.Id == id);
            if (tier is null) return Results.NotFound();
            var (name, colour, errors) = ValidateTier(input, id, all, requireName: false);
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            if (name is not null && name != tier.Name)
            {
                await RenameAsync(db, protector, tier.Name, name, ct);
                tier.Name = name;
            }

            if (colour is not null) tier.Colour = colour;
            await db.SaveChangesAsync(ct);
            return Results.Ok((await TierDtosAsync(db, ct)).Single(t => t.Id == id));
        });

        tiers.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            var tier = (await TierDtosAsync(db, ct)).FirstOrDefault(t => t.Id == id);
            if (tier is null) return Results.NotFound();
            if (tier.InUse) return Results.Conflict(tier);
            await db.ClientTiers.Where(t => t.Id == id).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });
    }

    /// <summary>Every CRM company with its tier: a pick in Kept, else the CRM's field, else a domain rule.</summary>
    private static async Task<List<ClientRowDto>> RowsAsync(KeptDbContext db, ClientResolver resolver, TimeProvider clock, CancellationToken ct)
    {
        var records = await db.CrmRecords.AsNoTracking().ToListAsync(ct);
        var companies = records.Where(r => r.Kind == CrmRecordKind.Company).DistinctBy(r => r.ExternalId).ToList();
        if (companies.Count == 0)
        {
            return [];
        }

        await resolver.LoadAsync(ct);
        var people = records.Where(r => r.Kind == CrmRecordKind.Person && r.CompanyExternalId is not null).ToLookup(r => r.CompanyExternalId!);
        var picks = await db.ClientTierAssignments.AsNoTracking().ToDictionaryAsync(a => a.CompanyExternalId, a => a.Tier, ct);
        var rules = await db.ClientTierRules.AsNoTracking().ToListAsync(ct);
        var ownerIds = companies.Select(c => c.OwnerUserId).OfType<Guid>().Distinct().ToList();
        var owners = await db.Users.AsNoTracking().Where(u => ownerIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);

        var since = clock.GetUtcNow().AddDays(-SuggestionDays);
        var senders = await db.TriggerThreads.AsNoTracking().Where(t => t.LastInboundAt >= since).Select(t => new { t.ThreadId, t.SenderEmail }).ToListAsync(ct);
        var threads = senders.DistinctBy(s => s.ThreadId)
            .Select(s => resolver.CompanyOf(s.SenderEmail)?.ExternalId).OfType<string>()
            .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());

        return companies.Select(c =>
        {
            var contacts = people[c.ExternalId].ToList();
            var domains = new List<string>();
            if (c.Domain is not null) domains.Add(c.Domain);
            domains.AddRange(contacts.SelectMany(x => x.Emails).Select(e => e[(e.LastIndexOf('@') + 1)..])
                .Where(d => d.Length > 0 && !resolver.OrgDomains.Contains(d)).Distinct().Where(d => !domains.Contains(d)).Take(3));
            var ruleTier = domains.Select(d => ClientTiers.RuleTier("x@" + d, rules)).FirstOrDefault(t => t is not null);
            var kept = picks.GetValueOrDefault(c.ExternalId);
            var (tier, source) = ClientTiers.Pick(kept, c.Tier, ruleTier);
            return new ClientRowDto(c.ExternalId, c.Name, domains, c.OwnerUserId, c.OwnerUserId is { } o ? owners.GetValueOrDefault(o) : null,
                contacts.Count, threads.GetValueOrDefault(c.ExternalId), tier, source, kept, c.Tier, ruleTier);
        }).ToList();
    }

    private static async Task PickAsync(KeptDbContext db, IReadOnlyCollection<string> ids, string? tier, Guid by, DateTimeOffset now, CancellationToken ct)
    {
        var existing = await db.ClientTierAssignments.Where(a => ids.Contains(a.CompanyExternalId)).ToDictionaryAsync(a => a.CompanyExternalId, ct);
        foreach (var id in ids)
        {
            if (tier is null)
            {
                if (existing.TryGetValue(id, out var gone)) db.ClientTierAssignments.Remove(gone);
                continue;
            }

            if (!existing.TryGetValue(id, out var a))
            {
                a = new ClientTierAssignment { CompanyExternalId = id, Tier = tier };
                db.ClientTierAssignments.Add(a);
            }

            a.Tier = tier;
            a.SetByUserId = by;
            a.SetAt = now;
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Null clears the pick; otherwise it must be one of the tiers, matched in any case.</summary>
    private static async Task<(string? Name, Dictionary<string, string[]> Errors)> TierNameAsync(KeptDbContext db, string? tier, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(tier)) return (null, errors);
        var hit = (await ClientTierCatalog.ListAsync(db, ct)).FirstOrDefault(t => ClientTierCatalog.Same(t.Name, tier));
        if (hit is null) errors["tier"] = ["Choose one of the tiers."];
        return (hit?.Name, errors);
    }

    private static (string? Name, string? Colour, Dictionary<string, string[]> Errors) ValidateTier(TierInput input, Guid? id, IReadOnlyList<ClientTier> all, bool requireName)
    {
        var errors = new Dictionary<string, string[]>();
        var name = input.Name?.Trim();
        if (name is not null || requireName)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 100) errors["name"] = ["Name the tier (at most 100 characters)."];
            else if (string.Equals(name, "none", StringComparison.OrdinalIgnoreCase)) errors["name"] = ["That name is reserved."];
            else if (all.Any(t => t.Id != id && ClientTierCatalog.Same(t.Name, name))) errors["name"] = ["There is already a tier with this name."];
        }

        var colour = input.Colour?.Trim().ToLowerInvariant();
        if (colour is not null && !ClientTierColours.All.Contains(colour)) errors["colour"] = ["Pick one of the colours."];
        return (name, colour, errors);
    }

    /// <summary>A rename follows the tier everywhere it is named: picks, rules, policies, CRM records and the CRM's value map.</summary>
    private static async Task RenameAsync(KeptDbContext db, ISecretProtector protector, string from, string to, CancellationToken ct)
    {
        await db.ClientTierAssignments.Where(a => a.Tier == from).ExecuteUpdateAsync(s => s.SetProperty(a => a.Tier, to), ct);
        await db.ClientTierRules.Where(r => r.Tier == from).ExecuteUpdateAsync(s => s.SetProperty(r => r.Tier, to), ct);
        await db.ResponsePolicies.Where(r => r.ClientTier == from).ExecuteUpdateAsync(s => s.SetProperty(r => r.ClientTier, to), ct);
        await db.CrmRecords.Where(r => r.Tier == from).ExecuteUpdateAsync(s => s.SetProperty(r => r.Tier, to), ct);
        var crm = await TwentyAsync(db, ct);
        if (crm?.CredentialsCiphertext is { } cipher)
        {
            var settings = Twenty.TwentySettings.FromJson(protector.Unprotect(cipher));
            if (settings.TierMap is { } map && map.Values.Contains(from))
            {
                var tracked = await db.Connections.SingleAsync(c => c.Id == crm.Id, ct);
                tracked.CredentialsCiphertext = protector.Protect((settings with { TierMap = map.ToDictionary(kv => kv.Key, kv => kv.Value == from ? to : kv.Value) }).ToJson());
            }
        }
    }

    private static async Task<List<TierDto>> TierDtosAsync(KeptDbContext db, CancellationToken ct)
    {
        var tiers = await ClientTierCatalog.ListAsync(db, ct);
        var picks = await db.ClientTierAssignments.AsNoTracking().Select(a => a.Tier).ToListAsync(ct);
        var rules = await db.ClientTierRules.AsNoTracking().Select(r => r.Tier).ToListAsync(ct);
        var policies = await db.ResponsePolicies.AsNoTracking().Where(x => x.ClientTier != null).Select(x => x.ClientTier!).ToListAsync(ct);
        var crm = await db.CrmRecords.AsNoTracking().Where(x => x.Tier != null).Select(x => x.Tier!).ToListAsync(ct);
        static int Count(List<string> names, string name) => names.Count(n => ClientTierCatalog.Same(n, name));
        return tiers.Select(t => new TierDto(t.Id, t.Name, t.Colour, t.Position, Count(picks, t.Name), Count(rules, t.Name), Count(policies, t.Name), Count(crm, t.Name))).ToList();
    }

    private static Task<Connection?> TwentyAsync(KeptDbContext db, CancellationToken ct) =>
        db.Connections.AsNoTracking().Where(c => c.Provider == Providers.Twenty && c.Status != ConnectionStatus.Disconnected)
            .OrderBy(c => c.IsSample).ThenBy(c => c.ConnectedAt).FirstOrDefaultAsync(ct);

    private static async Task<ClientsCrmDto> CrmAsync(KeptDbContext db, ISecretProtector protector, CancellationToken ct)
    {
        var crm = await TwentyAsync(db, ct);
        if (crm is null)
        {
            return new ClientsCrmDto(false, null, null, null, null, 0);
        }

        string? field = null;
        var detected = false;
        if (crm.CredentialsCiphertext is { } cipher)
        {
            var settings = Twenty.TwentySettings.FromJson(protector.Unprotect(cipher));
            field = settings.EffectiveTierField;
            detected = field is not null && string.IsNullOrWhiteSpace(settings.TierField);
        }

        var companies = await db.CrmRecords.CountAsync(r => r.Kind == CrmRecordKind.Company, ct);
        var key = JobLease.SyncKey(crm.Id);
        var error = await db.JobLeases.AsNoTracking().Where(j => j.Key == key).Select(j => j.LastError).FirstOrDefaultAsync(ct);
        return new ClientsCrmDto(true, crm.Id, crm.Provider, field, crm.LastSyncedAt, companies, detected, error);
    }
}
