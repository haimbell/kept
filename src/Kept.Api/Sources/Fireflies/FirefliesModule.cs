using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Security;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.Fireflies;

/// <param name="ApiKey">From Fireflies → Integrations → Fireflies API; empty keeps the saved one.</param>
public sealed record FirefliesInput(string? ApiKey);

/// <summary>The Fireflies connection for the admin; the key is never sent back.</summary>
/// <param name="Account">Whose key it is.</param>
/// <param name="Meetings">Meetings the last read looked at; null until the first read.</param>
/// <param name="Items">Action items in them, for anyone.</param>
/// <param name="Assigned">Of those, the ones for people in Kept: each waits for that person's Accept.</param>
public sealed record FirefliesStatusDto(string? Account, int? Meetings, int? Items, int? Assigned, DateTimeOffset? ReadAt);

/// <summary>
/// PUT <c>/api/connections/fireflies</c>: an admin connects (or re-keys) the org's Fireflies. The key is checked with
/// Fireflies before it is saved, and the first read runs on the runner's next pass. Disconnect is the usual DELETE.
/// </summary>
public sealed class FirefliesModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPut("/api/connections/fireflies", async (FirefliesInput input, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, ISecretProtector protector,
            IFirefliesClient fireflies, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            var existing = await db.Connections.FirstOrDefaultAsync(c => c.Provider == SignalProviders.Fireflies && !c.IsSample, ct);
            var previous = existing?.CredentialsCiphertext is { } cipher ? FirefliesSettings.FromJson(protector.Unprotect(cipher)) : null;
            var apiKey = string.IsNullOrWhiteSpace(input.ApiKey) ? previous?.ApiKey : input.ApiKey.Trim();
            if (string.IsNullOrEmpty(apiKey) || apiKey.Length > 500)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["apiKey"] = ["Paste the API key from Fireflies → Integrations → Fireflies API."] });
            }

            FirefliesAccount account;
            try
            {
                account = await fireflies.AccountAsync(apiKey, ct);
            }
            catch (ConnectorAuthException)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["apiKey"] = ["Fireflies didn't accept this key. Copy it again from Integrations → Fireflies API."] });
            }
            catch (HttpRequestException)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["apiKey"] = ["Couldn't reach Fireflies to check the key. Try again in a minute."] });
            }

            var settings = new FirefliesSettings(apiKey, account.Email);
            if (existing is null)
            {
                existing = new Connection { Provider = SignalProviders.Fireflies, Scope = ConnectionScope.Org, ConnectedById = me.Id, DisplayName = "Fireflies", ConnectedAt = clock.GetUtcNow() };
                db.Connections.Add(existing);
            }

            existing.CredentialsCiphertext = protector.Protect(settings.ToJson());
            existing.Status = ConnectionStatus.Active;
            await ConnectionsModule.Schedule(db, existing.Id, clock.GetUtcNow(), ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new ConnectionDto(existing.Id, existing.Provider, existing.Scope, existing.DisplayName, existing.Status, existing.ConnectedAt, existing.LastSyncedAt,
                null, null, Fireflies: Status(settings.ToJson(), existing.SyncCursor)));
        }).RequireAuthorization();
    }

    public static FirefliesStatusDto Status(string json, string? cursor)
    {
        var state = FirefliesSyncState.Parse(cursor);
        return new FirefliesStatusDto(FirefliesSettings.FromJson(json).Account, state.Meetings, state.Items, state.Assigned, state.ReadAt);
    }
}
