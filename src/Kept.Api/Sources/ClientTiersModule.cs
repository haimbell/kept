using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Policies;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources;

public sealed record ClientTierRuleDto(Guid Id, string Pattern, string Tier);

public sealed record ClientTierInput(string? Pattern, string? Tier);

public sealed record CrmTierSourceDto(bool Connected, string? Provider, string? TierField, int Companies, int People);

public sealed record ClientTiersDto(IReadOnlyList<ClientTierRuleDto> Rules, CrmTierSourceDto Crm);

/// <summary>
/// Client tier rules: <c>/api/client-tiers</c>, the fallback under Settings → Clients. Admin rules map a domain or an
/// email to a tier; the CRM's tier field, and above it a tier chosen in Kept for the company, override them. A rule
/// naming a tier that isn't in the list adds it.
/// </summary>
public sealed class ClientTiersModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/client-tiers").RequireAuthorization();

        group.MapGet("/", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, Kept.Core.Security.ISecretProtector protector, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsManager) return Results.Forbid();
            var rules = await db.ClientTierRules.AsNoTracking().OrderBy(r => r.Tier).ThenBy(r => r.Pattern)
                .Select(r => new ClientTierRuleDto(r.Id, r.Pattern, r.Tier)).ToListAsync(ct);
            var crm = await db.Connections.AsNoTracking().Where(c => c.Provider == Providers.Twenty).OrderBy(c => c.IsSample).FirstOrDefaultAsync(ct);
            string? field = null;
            if (crm?.CredentialsCiphertext is { } cipher)
            {
                field = Twenty.TwentySettings.FromJson(protector.Unprotect(cipher)).EffectiveTierField;
            }

            var companies = await db.CrmRecords.CountAsync(r => r.Kind == Kept.Core.Integrations.CrmRecordKind.Company, ct);
            var people = await db.CrmRecords.CountAsync(r => r.Kind == Kept.Core.Integrations.CrmRecordKind.Person, ct);
            return Results.Ok(new ClientTiersDto(rules, new CrmTierSourceDto(crm is not null, crm?.Provider, field, companies, people)));
        });

        group.MapPost("/", async (ClientTierInput input, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            var (pattern, tier, errors) = await ValidateAsync(input, null, db, ct);
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            tier = (await Clients.ClientTierCatalog.FindOrAddAsync(db, tier, ct)).Name;
            var rule = new ClientTierRule { Pattern = pattern, Tier = tier };
            db.ClientTierRules.Add(rule);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/client-tiers/{rule.Id}", new ClientTierRuleDto(rule.Id, rule.Pattern, rule.Tier));
        });

        group.MapPut("/{id:guid}", async (Guid id, ClientTierInput input, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            var rule = await db.ClientTierRules.SingleOrDefaultAsync(r => r.Id == id, ct);
            if (rule is null) return Results.NotFound();
            var (pattern, tier, errors) = await ValidateAsync(input, id, db, ct);
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            rule.Pattern = pattern;
            rule.Tier = (await Clients.ClientTierCatalog.FindOrAddAsync(db, tier, ct)).Name;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new ClientTierRuleDto(rule.Id, rule.Pattern, rule.Tier));
        });

        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            return await db.ClientTierRules.Where(r => r.Id == id).ExecuteDeleteAsync(ct) == 0 ? Results.NotFound() : Results.NoContent();
        });
    }

    private static async Task<(string Pattern, string Tier, Dictionary<string, string[]> Errors)> ValidateAsync(ClientTierInput input, Guid? id, KeptDbContext db, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var pattern = (input.Pattern ?? "").Trim().ToLowerInvariant().TrimStart('*').TrimStart('@');
        var tier = (input.Tier ?? "").Trim();
        var at = pattern.IndexOf('@');
        var domain = at >= 0 ? pattern[(at + 1)..] : pattern;
        if (pattern.Length is 0 or > 320 || pattern.Contains(' ') || !domain.Contains('.') || pattern.Count(c => c == '@') > 1)
        {
            errors["pattern"] = ["Use a domain (brightpath.com) or an email address."];
        }
        else if (await db.ClientTierRules.AnyAsync(r => r.Pattern == pattern && r.Id != id, ct))
        {
            errors["pattern"] = ["There is already a rule for this."];
        }

        if (tier.Length is 0 or > 100) errors["tier"] = ["Name the tier (at most 100 characters)."];
        return (pattern, tier, errors);
    }
}
