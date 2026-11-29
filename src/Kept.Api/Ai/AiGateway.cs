using System.Diagnostics;
using Kept.Core.Ai;
using Kept.Core.Security;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Ai;

/// <summary>Who and what a call is for, for metering: feature, person, task and goal.</summary>
public sealed record AiCall(string Feature, Guid? UserId, Guid? WorkItemId = null, Guid? GoalId = null);

public enum AiCallStatus
{
    Ok = 0,

    /// <summary>No enabled provider serves this feature.</summary>
    Unavailable = 1,

    /// <summary>The budget is spent and this feature pauses at the limit.</summary>
    OverBudget = 2,

    Refused = 3,
    Error = 4,
}

public sealed record AiCallResult<T>(AiCallStatus Status, T? Value, string? Model = null, decimal Cost = 0)
{
    public bool Ok => Status == AiCallStatus.Ok;
}

/// <summary>The provider and model a feature would use right now.</summary>
public sealed record AiRoute(AiProvider Provider, string Model);

/// <summary>
/// The one metering gateway: every AI call Kept makes, on any provider and with any key (the customer's own included),
/// goes through here and becomes an <see cref="AiUsage"/> row with tokens, cost from the price table, feature, person,
/// task, goal and latency. Budgets are checked before the call and alerts raised after it.
/// Runs inside the caller's org (set <c>ICurrentOrg</c> first outside a request).
/// </summary>
public sealed class AiGateway(KeptDbContext db, IAiClient client, ISecretProtector secrets, TimeProvider clock, ILogger<AiGateway> log)
{
    public async Task<AiRoute?> RouteAsync(string feature, CancellationToken ct = default)
    {
        // A key the vendor refused stays out until it's replaced: AI features are off rather than failing on every call.
        var providers = await db.AiProviders.AsNoTracking().Where(p => p.Enabled && p.KeyStatus != AiKeyStatus.Rejected).OrderBy(p => p.CreatedAt).ToListAsync(ct);
        var settings = await db.AiSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        // Embeddings are opt-in per provider (and Anthropic has none); chat features use any provider not limited to others.
        var candidates = feature == AiFeatures.Embedding
            ? providers.Where(p => p.Kind != AiProviderKind.Anthropic && p.EnabledFeatures.Contains(AiFeatures.Embedding))
            : providers.Where(p => p.EnabledFeatures.Count == 0 || p.EnabledFeatures.Contains(feature));
        foreach (var provider in candidates)
        {
            var chosen = settings?.FeatureModels.FirstOrDefault(f => f.Feature == feature && (f.ProviderId is null || f.ProviderId == provider.Id));
            var model = chosen?.Model ?? provider.Models.FirstOrDefault()
                        ?? (provider.Kind == AiProviderKind.Anthropic ? AiPrices.DefaultClaudeModel : null);
            if (model is not null)
            {
                return new AiRoute(provider, model);
            }
        }

        return null;
    }

    public async Task<AiCallResult<AiChatResult>> ChatAsync(AiCall call, AiChatRequest request, CancellationToken ct = default) =>
        await RunAsync(call, async (target, route) =>
        {
            var result = await client.ChatAsync(target, request, ct);
            return (result, result.InputTokens, result.OutputTokens, result.CachedTokens, result.Refused);
        }, ct);

    public async Task<AiCallResult<AiEmbedResult>> EmbedAsync(AiCall call, IReadOnlyList<string> inputs, CancellationToken ct = default) =>
        await RunAsync(call with { Feature = AiFeatures.Embedding }, async (target, route) =>
        {
            var result = await client.EmbedAsync(target, inputs, ct);
            return (result, result.InputTokens, 0, 0, false);
        }, ct);

    private async Task<AiCallResult<T>> RunAsync<T>(
        AiCall call, Func<AiTarget, AiRoute, Task<(T Value, int Input, int Output, int Cached, bool Refused)>> send, CancellationToken ct)
    {
        var route = await RouteAsync(call.Feature, ct);
        if (route is null)
        {
            return new AiCallResult<T>(AiCallStatus.Unavailable, default);
        }

        var settings = await db.AiSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new AiSettings();
        var budget = await BudgetAsync(call.UserId, settings, ct);
        var model = route.Model;
        if (budget.AtLimit)
        {
            switch (settings.AtLimit)
            {
                case BudgetAction.PauseNonEssential when !AiFeatures.IsEssential(call.Feature):
                    await RecordAsync(call, route.Provider, model, 0, 0, 0, 0, AiOutcome.OverBudget, ct);
                    return new AiCallResult<T>(AiCallStatus.OverBudget, default, model);
                case BudgetAction.CheaperModel:
                    model = Cheapest(route.Provider) ?? model;
                    break;
            }
        }

        var key = route.Provider.ApiKeyCiphertext is { } cipher ? secrets.Unprotect(cipher) : null;
        var target = new AiTarget(route.Provider.Kind, route.Provider.Endpoint, key, model);
        var watch = Stopwatch.StartNew();
        try
        {
            var (value, input, output, cached, refused) = await send(target, route);
            var cost = await RecordAsync(call, route.Provider, model, input, output, cached, (int)watch.ElapsedMilliseconds,
                refused ? AiOutcome.Refused : AiOutcome.Ok, ct);
            await AlertAsync(call.UserId, settings, ct);
            return new AiCallResult<T>(refused ? AiCallStatus.Refused : AiCallStatus.Ok, value, model, cost);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "AI call for {Feature} on {Provider} failed", call.Feature, route.Provider.Name);
            await RecordAsync(call, route.Provider, model, 0, 0, 0, (int)watch.ElapsedMilliseconds, AiOutcome.Error, ct);
            return new AiCallResult<T>(AiCallStatus.Error, default, model);
        }
    }

    private static string? Cheapest(AiProvider provider) =>
        provider.Models
            .Select(m => (Model: m, Price: AiPrices.Find(provider, m)))
            .Where(x => x.Price is not null)
            .OrderBy(x => x.Price!.InputPerMillion + x.Price.OutputPerMillion)
            .Select(x => x.Model)
            .FirstOrDefault();

    private async Task<decimal> RecordAsync(AiCall call, AiProvider provider, string model, int input, int output, int cached, int latencyMs,
        AiOutcome outcome, CancellationToken ct)
    {
        var cost = AiPrices.Cost(AiPrices.Find(provider, model), input, output, cached);
        db.AiUsage.Add(new AiUsage
        {
            ProviderId = provider.Id,
            Model = model,
            Feature = call.Feature,
            UserId = call.UserId,
            WorkItemId = call.WorkItemId,
            GoalId = call.GoalId,
            InputTokens = input,
            OutputTokens = output,
            CachedTokens = cached,
            Cost = cost,
            LatencyMs = latencyMs,
            Outcome = outcome,
            At = clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(ct);
        return cost;
    }

    public DateOnly MonthOf(DateTimeOffset at) => new(at.UtcDateTime.Year, at.UtcDateTime.Month, 1);

    private sealed record BudgetState(bool AtLimit);

    private async Task<BudgetState> BudgetAsync(Guid? userId, AiSettings settings, CancellationToken ct)
    {
        var (orgBudget, orgSpent, userSpent) = await SpentAsync(userId, ct);
        var atLimit = (orgBudget is { } b && b > 0 && orgSpent >= b)
                      || (userId is not null && settings.PerUserMonthlyBudget is { } u && u > 0 && userSpent >= u);
        return new BudgetState(atLimit);
    }

    private async Task<(decimal? OrgBudget, decimal OrgSpent, decimal UserSpent)> SpentAsync(Guid? userId, CancellationToken ct)
    {
        var month = MonthOf(clock.GetUtcNow());
        var from = new DateTimeOffset(month.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var orgBudget = await db.Organisations.Where(o => o.Id == db.CurrentOrgId).Select(o => o.MonthlyAiBudget).FirstOrDefaultAsync(ct);
        var usage = db.AiUsage.Where(u => u.At >= from);
        var orgSpent = await usage.SumAsync(u => u.Cost, ct);
        var userSpent = userId is { } id ? await usage.Where(u => u.UserId == id).SumAsync(u => u.Cost, ct) : 0m;
        return (orgBudget, orgSpent, userSpent);
    }

    /// <summary>Raises the 80% (or the org's threshold) and 100% alerts once per month, for the org and the person.</summary>
    private async Task AlertAsync(Guid? userId, AiSettings settings, CancellationToken ct)
    {
        var (orgBudget, orgSpent, userSpent) = await SpentAsync(userId, ct);
        var month = MonthOf(clock.GetUtcNow());
        var thresholds = new[] { Math.Clamp(settings.AlertPercent, 1, 99), 100 };
        var raised = await db.AiBudgetAlerts.Where(a => a.Month == month && (a.UserId == null || a.UserId == userId))
            .Select(a => new { a.UserId, a.Percent }).ToListAsync(ct);

        void Check(Guid? who, decimal? budget, decimal spent)
        {
            if (budget is not { } b || b <= 0)
            {
                return;
            }

            foreach (var percent in thresholds)
            {
                if (spent * 100 >= b * percent && !raised.Any(r => r.UserId == who && r.Percent == percent))
                {
                    db.AiBudgetAlerts.Add(new AiBudgetAlert { UserId = who, Month = month, Percent = percent, Spent = spent, Budget = b, At = clock.GetUtcNow() });
                    log.LogWarning("AI budget {Percent}% reached ({Spent:0.00} of {Budget:0.00}) for {Who}", percent, spent, b, who?.ToString() ?? "the org");
                }
            }
        }

        Check(null, orgBudget, orgSpent);
        if (userId is not null)
        {
            Check(userId, settings.PerUserMonthlyBudget, userSpent);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another call raised the same alert first.
            foreach (var entry in db.ChangeTracker.Entries<AiBudgetAlert>().Where(e => e.State == EntityState.Added).ToList())
            {
                entry.State = EntityState.Detached;
            }
        }
    }
}
