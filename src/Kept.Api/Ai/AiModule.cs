using System.Globalization;
using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Ai;
using Kept.Core.Security;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Ai;

public sealed record AiStatusDto(bool Available, bool Recap, bool EstimateHints, bool SemanticSearch);

public sealed record AiProviderDto(
    Guid Id, AiProviderKind Kind, string Name, string? Endpoint, IReadOnlyList<string> Models, string? KeyHint,
    IReadOnlyList<string> EnabledFeatures, IReadOnlyList<ModelPrice> Prices, bool Enabled, DateTimeOffset CreatedAt,
    AiKeyStatus KeyStatus, DateTimeOffset? KeyCheckedAt);

/// <param name="ApiKey">Write-only; replaces the stored key, which is then untested until the next check.</param>
public sealed record AiKeyRequest(string ApiKey);

/// <summary>A model this org uses (or has set as a provider's model) that neither Kept's table nor the provider prices.</summary>
public sealed record UnpricedModelDto(Guid ProviderId, string ProviderName, string Model, int Calls, long Tokens);

/// <param name="ApiKey">Write-only. Null keeps the stored key on update; an empty string removes it.</param>
public sealed record AiProviderRequest(
    AiProviderKind Kind, string Name, string? Endpoint = null, string? ApiKey = null, string[]? Models = null,
    string[]? EnabledFeatures = null, ModelPrice[]? Prices = null, bool Enabled = true);

public sealed record AiSettingsDto(
    decimal? MonthlyBudget, decimal? PerUserMonthlyBudget, int AlertPercent, BudgetAction AtLimit, bool KeepTextOutOfPrompts,
    IReadOnlyList<FeatureModel> FeatureModels);

/// <param name="Problem">
/// rejected (401/403: the key is wrong, revoked or for another vendor), unreachable (network, timeout, 429, 5xx: try
/// again) or failed (anything else); null when the key works. Never carries the key.
/// </param>
/// <param name="Models">The vendor's chat models, for picking the default; empty when they couldn't be listed.</param>
/// <param name="Provider">The provider with the result saved as its key status.</param>
public sealed record AiKeyCheckDto(bool Ok, string? Problem, IReadOnlyList<string> Models, AiProviderDto? Provider = null);

public sealed record SpendRowDto(string Key, string Label, decimal Cost, int Calls);

public sealed record SpendWeekDto(DateOnly WeekStart, decimal Cost, bool Partial);

public sealed record AiAlertDto(Guid Id, Guid? UserId, string? UserName, DateOnly Month, int Percent, decimal Spent, decimal Budget, DateTimeOffset At);

public sealed record AiSpendDto(
    DateTimeOffset From, DateTimeOffset To, decimal Total, int Calls, decimal MonthSpent, decimal? MonthlyBudget, int ActivePeople,
    decimal PerActivePerson, long ChatbotTokens, int ChatbotCalls, IReadOnlyList<SpendWeekDto> ByWeek, IReadOnlyList<SpendRowDto> ByFeature,
    IReadOnlyList<SpendRowDto> ByUser, IReadOnlyList<SpendRowDto> ByModel, IReadOnlyList<SpendRowDto> ByProvider, IReadOnlyList<SpendRowDto> ByGoal,
    IReadOnlyList<AiAlertDto> Alerts, IReadOnlyList<UnpricedModelDto> Unpriced);

/// <summary>
/// AI providers (bring your own key: Anthropic, OpenAI, any OpenAI-compatible endpoint), budgets and the spend report.
/// GET /api/ai/status is for everyone (the task panel shows "Recap" only when a provider exists); the rest is admin-only.
/// </summary>
public sealed class AiModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/ai/status", async (AiGateway ai, CancellationToken ct) =>
        {
            var recap = await ai.RouteAsync(AiFeatures.Recap, ct) is not null;
            var hints = await ai.RouteAsync(AiFeatures.EstimateHint, ct) is not null;
            var semantic = await ai.RouteAsync(AiFeatures.Embedding, ct) is not null;
            return new AiStatusDto(recap || hints || semantic, recap, hints, semantic);
        }).RequireAuthorization();

        var admin = app.MapGroup("/api/ai").RequireAuthorization(p => p.RequireRole(Roles.Admin));

        admin.MapGet("/providers", async (KeptDbContext db, ISecretProtector secrets, CancellationToken ct) =>
            (await db.AiProviders.AsNoTracking().OrderBy(p => p.CreatedAt).ToListAsync(ct)).Select(p => Dto(p, secrets)));

        admin.MapPost("/providers", async (AiProviderRequest request, KeptDbContext db, ISecretProtector secrets, CancellationToken ct) =>
        {
            var errors = Validate(request);
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var provider = new AiProvider { Name = "" };
            Apply(provider, request, secrets);
            db.AiProviders.Add(provider);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/ai/providers/{provider.Id}", Dto(provider, secrets));
        });

        admin.MapPut("/providers/{id:guid}", async (Guid id, AiProviderRequest request, KeptDbContext db, ISecretProtector secrets, CancellationToken ct) =>
        {
            var errors = Validate(request);
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var provider = await db.AiProviders.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (provider is null)
            {
                return Results.NotFound();
            }

            Apply(provider, request, secrets);
            await db.SaveChangesAsync(ct);
            return Results.Ok(Dto(provider, secrets));
        });

        admin.MapDelete("/providers/{id:guid}", async (Guid id, KeptDbContext db, CancellationToken ct) =>
            await db.AiProviders.Where(p => p.Id == id).ExecuteDeleteAsync(ct) == 0 ? Results.NotFound() : Results.NoContent());

        // A free check (lists models, no tokens) that the stored key works, with the vendor's chat models so the admin
        // can pick the default (saved as the provider's first model). The key never leaves the server.
        admin.MapPost("/providers/{id:guid}/test", async (Guid id, KeptDbContext db, ISecretProtector secrets, IAiClient client, TimeProvider clock, CancellationToken ct) =>
        {
            var provider = await db.AiProviders.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (provider is null)
            {
                return Results.NotFound();
            }

            string? key;
            try
            {
                key = provider.ApiKeyCiphertext is { } cipher ? secrets.Unprotect(cipher) : null;
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                key = null;
            }

            AiKeyCheck check = key is null && provider.Kind != AiProviderKind.OpenAiCompatible
                ? new AiKeyCheck(AiKeyProblem.Rejected, [])
                : await client.CheckKeyAsync(new AiTarget(provider.Kind, provider.Endpoint, key, provider.Models.FirstOrDefault() ?? AiPrices.DefaultClaudeModel), ct);
            provider.KeyStatus = check.Problem switch
            {
                null => AiKeyStatus.Ok,
                AiKeyProblem.Rejected => AiKeyStatus.Rejected,
                AiKeyProblem.Unreachable => AiKeyStatus.Unreachable,
                _ => AiKeyStatus.Failed,
            };
            provider.KeyCheckedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            return Results.Ok(new AiKeyCheckDto(check.Problem is null, check.Problem?.ToString().ToLowerInvariant(), check.Models, Dto(provider, secrets)));
        });

        // Replace a provider's key without resending the rest. The key is encrypted at rest and never returned.
        admin.MapPut("/providers/{id:guid}/key", async (Guid id, AiKeyRequest request, KeptDbContext db, ISecretProtector secrets, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.ApiKey) || request.ApiKey.Length > 2000)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["apiKey"] = ["Paste the new key (up to 2000 characters)."] });
            }

            var provider = await db.AiProviders.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (provider is null)
            {
                return Results.NotFound();
            }

            provider.ApiKeyCiphertext = secrets.Protect(request.ApiKey.Trim());
            provider.KeyStatus = AiKeyStatus.Untested;
            provider.KeyCheckedAt = null;
            await db.SaveChangesAsync(ct);
            return Results.Ok(Dto(provider, secrets));
        });

        // An admin's price for one model on one provider (replaces any earlier one for that model); counts from now on.
        admin.MapPut("/providers/{id:guid}/prices", async (Guid id, ModelPrice request, KeptDbContext db, ISecretProtector secrets, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Model) || request.Model.Length > 200 || request.InputPerMillion is < 0 or > 100_000
                || request.OutputPerMillion is < 0 or > 100_000 || request.CachedPerMillion is < 0 or > 100_000 || request.SpeechPerMillionCharacters is < 0 or > 100_000)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["prices"] = ["Prices are USD per million tokens, 0 or more."] });
            }

            var provider = await db.AiProviders.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (provider is null)
            {
                return Results.NotFound();
            }

            var model = request.Model.Trim();
            var others = provider.Prices.Where(p => !string.Equals(p.Model, model, StringComparison.OrdinalIgnoreCase)).ToList();
            if (others.Count >= 50)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["prices"] = ["Up to 50 prices per provider."] });
            }

            provider.Prices = [.. others.Select(Copy), new ModelPrice
            {
                Model = model, InputPerMillion = request.InputPerMillion, OutputPerMillion = request.OutputPerMillion,
                CachedPerMillion = request.CachedPerMillion, SpeechPerMillionCharacters = request.SpeechPerMillionCharacters,
            }];
            await db.SaveChangesAsync(ct);
            return Results.Ok(Dto(provider, secrets));
        });

        // Drop the admin's price for a model; Kept's own table applies again (or none).
        admin.MapDelete("/providers/{id:guid}/prices", async (Guid id, string model, KeptDbContext db, ISecretProtector secrets, CancellationToken ct) =>
        {
            var provider = await db.AiProviders.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (provider is null)
            {
                return Results.NotFound();
            }

            provider.Prices = [.. provider.Prices.Where(p => !string.Equals(p.Model, model.Trim(), StringComparison.OrdinalIgnoreCase)).Select(Copy)];
            await db.SaveChangesAsync(ct);
            return Results.Ok(Dto(provider, secrets));
        });

        admin.MapGet("/prices", () => AiPrices.Defaults);

        admin.MapGet("/settings", async (KeptDbContext db, CancellationToken ct) => await SettingsDto(db, ct));

        admin.MapPut("/settings", async (AiSettingsDto request, KeptDbContext db, CancellationToken ct) =>
        {
            if (request.MonthlyBudget is < 0 or > 10_000_000 || request.PerUserMonthlyBudget is < 0 or > 10_000_000
                || request.AlertPercent is < 1 or > 99 || !Enum.IsDefined(request.AtLimit)
                || request.FeatureModels.Any(f => !AiFeatures.All.Contains(f.Feature) || string.IsNullOrWhiteSpace(f.Model) || f.Model.Length > 200))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["budget"] = ["Budgets are 0 or more, the alert 1–99%, and each feature model a known feature."] });
            }

            var org = await db.Organisations.SingleAsync(o => o.Id == db.CurrentOrgId, ct);
            org.MonthlyAiBudget = request.MonthlyBudget;
            var settings = await db.AiSettings.FirstOrDefaultAsync(ct);
            if (settings is null)
            {
                settings = new AiSettings();
                db.AiSettings.Add(settings);
            }

            settings.PerUserMonthlyBudget = request.PerUserMonthlyBudget;
            settings.AlertPercent = request.AlertPercent;
            settings.AtLimit = request.AtLimit;
            settings.KeepTextOutOfPrompts = request.KeepTextOutOfPrompts;
            settings.FeatureModels = [.. request.FeatureModels.Select(f => new FeatureModel { Feature = f.Feature, ProviderId = f.ProviderId, Model = f.Model.Trim() })];
            settings.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok(await SettingsDto(db, ct));
        });

        admin.MapPost("/alerts/{id:guid}/dismiss", async (Guid id, KeptDbContext db, CancellationToken ct) =>
            await db.AiBudgetAlerts.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.DismissedAt, DateTimeOffset.UtcNow), ct) == 0
                ? Results.NotFound()
                : Results.NoContent());

        admin.MapGet("/spend", async (int? days, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var now = clock.GetUtcNow();
            var from = now.AddDays(-Math.Clamp(days ?? 30, 1, 366));
            var usage = db.AiUsage.AsNoTracking().Where(u => u.At >= from);
            var total = await usage.SumAsync(u => u.Cost, ct);
            var calls = await usage.CountAsync(ct);

            var monthStart = new DateTimeOffset(now.UtcDateTime.Year, now.UtcDateTime.Month, 1, 0, 0, 0, TimeSpan.Zero);
            var monthSpent = await db.AiUsage.Where(u => u.At >= monthStart).SumAsync(u => u.Cost, ct);
            var budget = await db.Organisations.Where(o => o.Id == me.OrgId).Select(o => o.MonthlyAiBudget).SingleAsync(ct);

            var aiUsers = await usage.Where(u => u.UserId != null).Select(u => u.UserId!.Value).Distinct().ToListAsync(ct);
            var mcpUsers = await db.McpCalls.Where(c => c.At >= from).Select(c => c.UserId).Distinct().ToListAsync(ct);
            var active = aiUsers.Union(mcpUsers).Count();
            var chatbotTokens = await db.McpCalls.Where(c => c.At >= from).SumAsync(c => (long)c.ResponseTokens, ct);
            var chatbotCalls = await db.McpCalls.Where(c => c.At >= from).CountAsync(ct);

            // Five weeks, Monday to Sunday in the admin's time zone; the current one is partial.
            var today = me.Today(clock);
            var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
            var weeks = new List<SpendWeekDto>();
            for (var i = 4; i >= 0; i--)
            {
                var start = monday.AddDays(-7 * i);
                var s = Kept.Core.Scheduling.PlanningCalendar.At(start, TimeOnly.MinValue, me.TimeZone);
                var e = Kept.Core.Scheduling.PlanningCalendar.At(start.AddDays(7), TimeOnly.MinValue, me.TimeZone);
                weeks.Add(new SpendWeekDto(start, await db.AiUsage.Where(u => u.At >= s && u.At < e).SumAsync(u => u.Cost, ct), i == 0));
            }

            var byFeature = await usage.GroupBy(u => u.Feature).Select(g => new { g.Key, Cost = g.Sum(x => x.Cost), Calls = g.Count() }).ToListAsync(ct);
            var byModel = await usage.GroupBy(u => u.Model).Select(g => new { g.Key, Cost = g.Sum(x => x.Cost), Calls = g.Count() }).ToListAsync(ct);
            var byUser = await usage.GroupBy(u => u.UserId).Select(g => new { g.Key, Cost = g.Sum(x => x.Cost), Calls = g.Count() }).ToListAsync(ct);
            var byProvider = await usage.GroupBy(u => u.ProviderId).Select(g => new { g.Key, Cost = g.Sum(x => x.Cost), Calls = g.Count() }).ToListAsync(ct);
            // A call for a task counts toward the task's goal.
            var byGoal = await usage
                .Select(u => new { u.Cost, Goal = u.GoalId ?? db.WorkItems.Where(w => w.Id == u.WorkItemId).Select(w => w.GoalId).FirstOrDefault() })
                .Where(x => x.Goal != null)
                .GroupBy(x => x.Goal).Select(g => new { g.Key, Cost = g.Sum(x => x.Cost), Calls = g.Count() }).ToListAsync(ct);

            var userIds = byUser.Where(x => x.Key != null).Select(x => x.Key!.Value).ToList();
            var names = await db.Users.Where(u => u.OrgId == me.OrgId && userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
            var providers = await db.AiProviders.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name, ct);
            var goalIds = byGoal.Select(x => x.Key!.Value).ToList();
            var goals = await db.Goals.Where(g => goalIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.Title, ct);

            static List<SpendRowDto> Rows<T>(IEnumerable<T> rows, Func<T, string> key, Func<T, string> label, Func<T, decimal> cost, Func<T, int> count) =>
                [.. rows.Select(r => new SpendRowDto(key(r), label(r), cost(r), count(r))).OrderByDescending(r => r.Cost).ThenBy(r => r.Label, StringComparer.Ordinal)];

            // Models with no price anywhere count 0 toward the budget, so they are called out to be priced. That's each
            // provider's configured models and any it was actually called with in the window.
            var usedModels = await usage.Where(u => u.ProviderId != null)
                .GroupBy(u => new { u.ProviderId, u.Model })
                .Select(g => new { g.Key.ProviderId, g.Key.Model, Calls = g.Count(), Tokens = g.Sum(x => (long)x.InputTokens + x.OutputTokens + x.CachedTokens) })
                .ToListAsync(ct);
            var allProviders = await db.AiProviders.AsNoTracking().OrderBy(p => p.CreatedAt).ToListAsync(ct);
            var unpriced = allProviders
                .SelectMany(p => p.Models.Select(m => (Provider: p, Model: m))
                    .Concat(usedModels.Where(u => u.ProviderId == p.Id).Select(u => (Provider: p, u.Model))))
                .DistinctBy(x => (x.Provider.Id, x.Model.ToLowerInvariant()))
                .Where(x => AiPrices.Find(x.Provider, x.Model) is null)
                .Select(x =>
                {
                    var used = usedModels.Where(u => u.ProviderId == x.Provider.Id && string.Equals(u.Model, x.Model, StringComparison.OrdinalIgnoreCase)).ToList();
                    return new UnpricedModelDto(x.Provider.Id, x.Provider.Name, x.Model, used.Sum(u => u.Calls), used.Sum(u => u.Tokens));
                })
                .ToList();

            var monthKey = DateOnly.FromDateTime(monthStart.UtcDateTime);
            var alerts = await db.AiBudgetAlerts.AsNoTracking().Where(a => a.Month == monthKey && a.DismissedAt == null).OrderByDescending(a => a.At).ToListAsync(ct);
            var alertUserIds = alerts.Where(a => a.UserId != null).Select(a => a.UserId!.Value).ToList();
            var alertNames = await db.Users.Where(u => u.OrgId == me.OrgId && alertUserIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);

            return Results.Ok(new AiSpendDto(
                from, now, total, calls, monthSpent, budget, active, active == 0 ? 0 : Math.Round(total / active, 4), chatbotTokens, chatbotCalls, weeks,
                Rows(byFeature, x => x.Key, x => x.Key, x => x.Cost, x => x.Calls),
                Rows(byUser, x => x.Key?.ToString() ?? "", x => x.Key is { } u ? names.GetValueOrDefault(u, "?") : "", x => x.Cost, x => x.Calls),
                Rows(byModel, x => x.Key, x => x.Key, x => x.Cost, x => x.Calls),
                Rows(byProvider, x => x.Key?.ToString() ?? "", x => x.Key is { } p ? providers.GetValueOrDefault(p, "?") : "", x => x.Cost, x => x.Calls),
                Rows(byGoal, x => x.Key!.Value.ToString(), x => goals.GetValueOrDefault(x.Key!.Value, "?"), x => x.Cost, x => x.Calls),
                [.. alerts.Select(a => new AiAlertDto(a.Id, a.UserId, a.UserId is { } u ? alertNames.GetValueOrDefault(u) : null, a.Month, a.Percent, a.Spent, a.Budget, a.At))],
                unpriced));
        });
    }

    private static async Task<AiSettingsDto> SettingsDto(KeptDbContext db, CancellationToken ct)
    {
        var budget = await db.Organisations.Where(o => o.Id == db.CurrentOrgId).Select(o => o.MonthlyAiBudget).SingleAsync(ct);
        var s = await db.AiSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new AiSettings();
        return new AiSettingsDto(budget, s.PerUserMonthlyBudget, s.AlertPercent, s.AtLimit, s.KeepTextOutOfPrompts, s.FeatureModels);
    }

    private static AiProviderDto Dto(AiProvider p, ISecretProtector secrets)
    {
        string? hint = null;
        if (p.ApiKeyCiphertext is { } cipher)
        {
            try
            {
                var key = secrets.Unprotect(cipher);
                hint = key.Length >= 4 ? key[^4..] : "";
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                hint = "";
            }
        }

        return new AiProviderDto(p.Id, p.Kind, p.Name, p.Endpoint, p.Models, hint, p.EnabledFeatures, p.Prices, p.Enabled, p.CreatedAt, p.KeyStatus, p.KeyCheckedAt);
    }

    private static ModelPrice Copy(ModelPrice x) => new()
    {
        Model = x.Model, InputPerMillion = x.InputPerMillion, OutputPerMillion = x.OutputPerMillion,
        CachedPerMillion = x.CachedPerMillion, SpeechPerMillionCharacters = x.SpeechPerMillionCharacters,
    };

    private static Dictionary<string, string[]> Validate(AiProviderRequest r)
    {
        var errors = new Dictionary<string, string[]>();
        if (!Enum.IsDefined(r.Kind))
        {
            errors["kind"] = ["Use anthropic, openAi or openAiCompatible."];
        }

        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Length > 200)
        {
            errors["name"] = ["Give it a name of up to 200 characters."];
        }

        if (!string.IsNullOrWhiteSpace(r.Endpoint)
            && (r.Endpoint.Length > 2000 || !Uri.TryCreate(r.Endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")))
        {
            errors["endpoint"] = ["Use an http or https URL."];
        }
        else if (r.Kind == AiProviderKind.OpenAiCompatible && string.IsNullOrWhiteSpace(r.Endpoint))
        {
            errors["endpoint"] = ["An OpenAI-compatible provider needs its endpoint, e.g. http://ollama:11434/v1."];
        }

        if (r.Models is { } models && (models.Length > 20 || models.Any(m => string.IsNullOrWhiteSpace(m) || m.Length > 200)))
        {
            errors["models"] = ["Up to 20 model names."];
        }

        if (r.EnabledFeatures is { } features && features.Any(f => !AiFeatures.All.Contains(f)))
        {
            errors["enabledFeatures"] = [$"Use: {string.Join(", ", AiFeatures.All)}."];
        }

        if (r.ApiKey?.Length > 2000)
        {
            errors["apiKey"] = ["That key is too long."];
        }

        if (r.Prices is { } prices && (prices.Length > 50 || prices.Any(p => string.IsNullOrWhiteSpace(p.Model) || p.InputPerMillion < 0 || p.OutputPerMillion < 0
                                                                            || p.CachedPerMillion < 0 || p.SpeechPerMillionCharacters < 0)))
        {
            errors["prices"] = ["Prices are per million tokens, 0 or more."];
        }

        return errors;
    }

    private static void Apply(AiProvider p, AiProviderRequest r, ISecretProtector secrets)
    {
        var endpoint = string.IsNullOrWhiteSpace(r.Endpoint) ? null : r.Endpoint.Trim();
        // A new key, kind or endpoint means the last check no longer says anything.
        if (r.ApiKey is not null || p.Kind != r.Kind || p.Endpoint != endpoint)
        {
            p.KeyStatus = AiKeyStatus.Untested;
            p.KeyCheckedAt = null;
        }

        p.Kind = r.Kind;
        p.Name = r.Name.Trim();
        p.Endpoint = endpoint;
        p.Models = r.Models is { Length: > 0 } models
            ? [.. models.Select(m => m.Trim()).Distinct(StringComparer.Ordinal)]
            : r.Kind == AiProviderKind.Anthropic ? [.. AiPrices.ClaudeModels] : [];
        p.EnabledFeatures = [.. (r.EnabledFeatures ?? []).Distinct(StringComparer.Ordinal)];
        p.Prices = [.. (r.Prices ?? []).Select(x => { var c = Copy(x); c.Model = c.Model.Trim(); return c; })];
        p.Enabled = r.Enabled;
        if (r.ApiKey is not null)
        {
            p.ApiKeyCiphertext = r.ApiKey.Length == 0 ? null : secrets.Protect(r.ApiKey.Trim());
        }
    }
}
