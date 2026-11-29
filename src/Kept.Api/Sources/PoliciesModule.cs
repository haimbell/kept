using System.Security.Claims;
using System.Security.Cryptography;
using Kept.Api.Platform;
using Kept.Core.Policies;
using Kept.Core.Security;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources;

public sealed record PolicyStatsDto(int Triggers, int? WithinTargetPercent, int? WithinDeadlinePercent);

public sealed record PolicyDto(
    Guid Id,
    string Name,
    string? Key,
    PolicyStatus Status,
    TriggerSource Source,
    string? ClientTier,
    bool CheckWording,
    IReadOnlyList<string> SenderFilters,
    Guid? SharedInboxConnectionId,
    AssignmentStrategy Assignment,
    Guid? NamedUserId,
    string? EligibleRole,
    IReadOnlyList<Guid> EligibleUserIds,
    Guid? BackupUserId,
    int TargetMinutes,
    int DeadlineMinutes,
    PolicyClock Clock,
    int? TaskEffortSeconds,
    int TaskMinBlockMinutes,
    Guid? TaskContextId,
    IReadOnlyList<EscalationStep> Escalation,
    bool NotifyOutsideHours,
    bool HasWebhookSecret,
    string? WebhookPath,
    PolicyStatsDto Stats);

public sealed record PolicyInput(
    string? Name,
    PolicyStatus Status,
    TriggerSource Source,
    string? ClientTier,
    bool CheckWording,
    List<string>? SenderFilters,
    Guid? SharedInboxConnectionId,
    AssignmentStrategy Assignment,
    Guid? NamedUserId,
    string? EligibleRole,
    List<Guid>? EligibleUserIds,
    Guid? BackupUserId,
    int TargetMinutes,
    int DeadlineMinutes,
    PolicyClock Clock,
    int? TaskEffortSeconds,
    int? TaskMinBlockMinutes,
    Guid? TaskContextId,
    List<EscalationStep>? Escalation,
    bool NotifyOutsideHours = false);

/// <summary>A created webhook policy or a rotated secret: the only time the secret is shown.</summary>
public sealed record PolicySecretDto(PolicyDto Policy, string? WebhookSecret);

public sealed record OptionPerson(Guid Id, string Name, string? JobRole);

public sealed record OptionRef(Guid Id, string Name);

public sealed record PolicyOptionsDto(IReadOnlyList<OptionPerson> People, IReadOnlyList<string> Roles, IReadOnlyList<OptionRef> Contexts, IReadOnlyList<string> Tiers, IReadOnlyList<OptionRef> SharedInboxes);

/// <summary>
/// Response policies: <c>/api/policies</c>. Admins edit them; managers may read them. A webhook policy gets a key
/// (its URL) and a secret shown once.
/// </summary>
public sealed class PoliciesModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/policies").RequireAuthorization();

        group.MapGet("/", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsManager) return Results.Forbid();
            var policies = await db.ResponsePolicies.AsNoTracking().OrderBy(x => x.CreatedAt).ToListAsync(ct);
            var stats = await StatsAsync(db, clock.GetUtcNow(), ct);
            return Results.Ok(policies.Select(x => ToDto(x, stats.GetValueOrDefault(x.Id))));
        });

        group.MapGet("/options", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsManager) return Results.Forbid();
            var people = await db.Users.AsNoTracking().Where(u => u.OrgId == me.OrgId).OrderBy(u => u.DisplayName)
                .Select(u => new OptionPerson(u.Id, u.DisplayName, u.JobRole)).ToListAsync(ct);
            var contexts = await db.Contexts.AsNoTracking().OrderBy(c => c.Name).Select(c => new OptionRef(c.Id, c.Name)).ToListAsync(ct);
            var tiers = (await Clients.ClientTierCatalog.ListAsync(db, ct)).Select(t => t.Name)
                .Concat(await db.ClientTierRules.AsNoTracking().Select(r => r.Tier).ToListAsync(ct))
                .Concat(await db.CrmRecords.AsNoTracking().Where(r => r.Tier != null).Select(r => r.Tier!).Distinct().ToListAsync(ct))
                .Concat(await db.ResponsePolicies.AsNoTracking().Where(r => r.ClientTier != null).Select(r => r.ClientTier!).ToListAsync(ct))
                .Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList();
            var inboxes = await db.Connections.AsNoTracking().Where(c => c.Provider == Providers.SharedGmail)
                .Select(c => new OptionRef(c.Id, c.DisplayName)).ToListAsync(ct);
            var roles = people.Select(x => x.JobRole).OfType<string>().Distinct().Order().ToList();
            return Results.Ok(new PolicyOptionsDto(people, roles, contexts, tiers, inboxes));
        });

        group.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsManager) return Results.Forbid();
            var policy = await db.ResponsePolicies.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            return policy is null ? Results.NotFound() : Results.Ok(ToDto(policy, (await StatsAsync(db, clock.GetUtcNow(), ct)).GetValueOrDefault(id)));
        });

        group.MapPost("/", async (PolicyInput input, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, ISecretProtector protector, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            var errors = await ValidateAsync(input, null, db, me.OrgId, ct);
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var policy = new ResponsePolicy { Name = input.Name!.Trim() };
            Apply(policy, input);
            string? secret = null;
            if (policy.Source == TriggerSource.Webhook)
            {
                policy.Key = await UniqueKeyAsync(db, PolicyMatch.Slug(policy.Name), ct);
                secret = NewSecret();
                policy.WebhookSecretCiphertext = protector.Protect(secret);
            }

            db.ResponsePolicies.Add(policy);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/policies/{policy.Id}", new PolicySecretDto(ToDto(policy, null), secret));
        });

        group.MapPut("/{id:guid}", async (Guid id, PolicyInput input, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, ISecretProtector protector, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            var policy = await db.ResponsePolicies.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (policy is null) return Results.NotFound();
            var errors = await ValidateAsync(input, id, db, me.OrgId, ct);
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            policy.Name = input.Name!.Trim();
            Apply(policy, input);
            string? secret = null;
            if (policy.Source == TriggerSource.Webhook && policy.Key is null)
            {
                policy.Key = await UniqueKeyAsync(db, PolicyMatch.Slug(policy.Name), ct);
            }

            if (policy.Source == TriggerSource.Webhook && policy.WebhookSecretCiphertext is null)
            {
                secret = NewSecret();
                policy.WebhookSecretCiphertext = protector.Protect(secret);
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(new PolicySecretDto(ToDto(policy, null), secret));
        });

        group.MapPost("/{id:guid}/webhook-secret", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, ISecretProtector protector, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            var policy = await db.ResponsePolicies.SingleOrDefaultAsync(x => x.Id == id && x.Source == TriggerSource.Webhook, ct);
            if (policy is null) return Results.NotFound();
            var secret = NewSecret();
            policy.WebhookSecretCiphertext = protector.Protect(secret);
            policy.Key ??= await UniqueKeyAsync(db, PolicyMatch.Slug(policy.Name), ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new PolicySecretDto(ToDto(policy, null), secret));
        });

        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            var deleted = await db.ResponsePolicies.Where(x => x.Id == id).ExecuteDeleteAsync(ct);
            return deleted == 0 ? Results.NotFound() : Results.NoContent();
        });
    }

    public static PolicyDto ToDto(ResponsePolicy x, PolicyStatsDto? stats) => new(
        x.Id, x.Name, x.Key, x.Status, x.Source, x.ClientTier, x.CheckWording, x.SenderFilters, x.SharedInboxConnectionId,
        x.Assignment, x.NamedUserId, x.EligibleRole, x.EligibleUserIds, x.BackupUserId, x.TargetMinutes, x.DeadlineMinutes, x.Clock,
        x.TaskEffortSeconds, x.TaskMinBlockMinutes, x.TaskContextId, x.Escalation, x.NotifyOutsideHours, x.WebhookSecretCiphertext is not null,
        x.Source == TriggerSource.Webhook && x.Key is not null ? $"/api/hooks/signup/{x.Key}" : null,
        stats ?? new PolicyStatsDto(0, null, null));

    /// <summary>Last 30 days per policy: triggers, and the share answered within target and deadline (of those decided).</summary>
    private static async Task<Dictionary<Guid, PolicyStatsDto>> StatsAsync(KeptDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var since = now.AddDays(-30);
        var rows = await (
                from t in db.TriggerEvents
                where t.PolicyId != null && t.OccurredAt >= since
                join w in db.WorkItems on t.Id equals w.TriggerEventId into ws
                from w in ws.DefaultIfEmpty()
                select new { PolicyId = t.PolicyId!.Value, t.ResolvedAt, w.TargetAt, w.DeadlineAt })
            .ToListAsync(ct);
        return rows.GroupBy(r => r.PolicyId).ToDictionary(g => g.Key, g =>
        {
            var decided = g.Where(r => r.ResolvedAt is not null || (r.DeadlineAt is { } d && d < now)).ToList();
            int? Share(Func<DateTimeOffset, DateTimeOffset?, bool> inTime) =>
                decided.Count == 0 ? null : decided.Count(r => r.ResolvedAt is { } at && inTime(at, r.TargetAt)) * 100 / decided.Count;
            int? WithinDeadline() =>
                decided.Count == 0 ? null : decided.Count(r => r.ResolvedAt is { } at && (r.DeadlineAt is null || at <= r.DeadlineAt)) * 100 / decided.Count;
            return new PolicyStatsDto(g.Count(), Share((at, target) => target is null || at <= target), WithinDeadline());
        });
    }

    internal static void Apply(ResponsePolicy policy, PolicyInput input)
    {
        policy.Status = input.Status;
        policy.Source = input.Source;
        policy.ClientTier = string.IsNullOrWhiteSpace(input.ClientTier) ? null : input.ClientTier.Trim();
        policy.CheckWording = input.CheckWording;
        policy.SenderFilters = [.. (input.SenderFilters ?? []).Select(f => f.Trim().ToLowerInvariant()).Where(f => f.Length > 0).Distinct()];
        policy.SharedInboxConnectionId = input.Source == TriggerSource.SharedInbox ? input.SharedInboxConnectionId : null;
        policy.Assignment = input.Assignment;
        policy.NamedUserId = input.Assignment == AssignmentStrategy.NamedPerson ? input.NamedUserId : null;
        policy.EligibleRole = input.Assignment == AssignmentStrategy.ByRole ? input.EligibleRole?.Trim() : null;
        policy.EligibleUserIds = [.. (input.EligibleUserIds ?? []).Distinct()];
        policy.BackupUserId = input.BackupUserId;
        policy.TargetMinutes = input.TargetMinutes;
        policy.DeadlineMinutes = input.DeadlineMinutes;
        policy.Clock = input.Clock;
        policy.TaskEffortSeconds = input.TaskEffortSeconds;
        policy.TaskMinBlockMinutes = input.TaskMinBlockMinutes ?? 15;
        policy.TaskContextId = input.TaskContextId;
        policy.Escalation = [.. (input.Escalation ?? []).OrderBy(s => s.AtPercent)];
        policy.NotifyOutsideHours = input.NotifyOutsideHours;
    }

    private static async Task<Dictionary<string, string[]>> ValidateAsync(PolicyInput input, Guid? id, KeptDbContext db, Guid orgId, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var name = input.Name?.Trim() ?? "";
        if (name.Length is 0 or > 200) errors["name"] = ["Give the policy a name (at most 200 characters)."];
        else if (await db.ResponsePolicies.AnyAsync(x => x.Name == name && x.Id != id, ct)) errors["name"] = ["Another policy has this name."];
        if (input.TargetMinutes <= 0) errors["targetMinutes"] = ["The target must be at least a minute."];
        if (input.DeadlineMinutes < input.TargetMinutes) errors["deadlineMinutes"] = ["The deadline can't be before the target."];
        if (input.DeadlineMinutes > 60 * 24 * 30) errors["deadlineMinutes"] = ["At most 30 days of working time."];
        if (input.TaskEffortSeconds is < 60 or > 8 * 3600) errors["taskEffortSeconds"] = ["Between one minute and eight hours."];
        if (input.TaskMinBlockMinutes is < 5 or > 240) errors["taskMinBlockMinutes"] = ["Between 5 and 240 minutes."];
        if (input.Assignment == AssignmentStrategy.NamedPerson && input.NamedUserId is null) errors["namedUserId"] = ["Choose the person."];
        if (input.Assignment == AssignmentStrategy.ByRole && string.IsNullOrWhiteSpace(input.EligibleRole)) errors["eligibleRole"] = ["Choose the role."];
        if ((input.Escalation ?? []).Any(s => s.AtPercent is < 0 or > 100)) errors["escalation"] = ["Steps are a share of the deadline, 0 to 100."];
        if ((input.SenderFilters ?? []).Any(f => f.Trim().Length is 0 or > 320 || f.Contains(' '))) errors["senderFilters"] = ["Use a domain or an email address."];

        var userIds = new[] { input.NamedUserId, input.BackupUserId }.OfType<Guid>().Concat(input.EligibleUserIds ?? []).Distinct().ToList();
        if (userIds.Count > 0 && await db.Users.CountAsync(u => u.OrgId == orgId && userIds.Contains(u.Id), ct) != userIds.Count)
        {
            errors["people"] = ["Choose people from your organisation."];
        }

        if (input.TaskContextId is { } context && !await db.Contexts.AnyAsync(c => c.Id == context, ct)) errors["taskContextId"] = ["Unknown context."];
        if (input.SharedInboxConnectionId is { } inbox && !await db.Connections.AnyAsync(c => c.Id == inbox && c.Provider == Providers.SharedGmail, ct))
        {
            errors["sharedInboxConnectionId"] = ["Unknown shared inbox."];
        }

        return errors;
    }

    internal static async Task<string> UniqueKeyAsync(KeptDbContext db, string slug, CancellationToken ct)
    {
        var all = db.ResponsePolicies.IgnoreQueryFilters([KeptDbContext.OrgFilter]);
        var key = slug;
        for (var n = 2; await all.AnyAsync(x => x.Key == key, ct); n++)
        {
            key = $"{slug}-{n}";
        }

        return key;
    }

    /// <summary>32 random bytes, URL-safe.</summary>
    public static string NewSecret() => "whsec_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
