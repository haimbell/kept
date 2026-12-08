using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Access;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Mcp;

public sealed record McpInfoDto(string McpUrl, IReadOnlyList<string> Scopes, int ToolCallsLast30Days, long ResponseTokensLast30Days);

public sealed record AccessTokenDto(Guid Id, string Name, string Prefix, IReadOnlyList<string> Scopes, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt, DateTimeOffset? LastUsedAt);

/// <param name="Token">Shown once, when the token is created; only its hash is kept.</param>
public sealed record CreatedTokenDto(AccessTokenDto Info, string Token);

public sealed record CreateTokenRequest(string Name, string[]? Scopes = null, int? ExpiresInDays = null);

public sealed record ConnectedClientDto(Guid Id, string Name, IReadOnlyList<string> Scopes, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt);

/// <summary>
/// Settings, Connect your chatbot: the MCP URL, personal access tokens for clients without OAuth, and the OAuth clients
/// the person approved. Each person manages only their own; revoking takes effect on the next call.
/// </summary>
public sealed class ChatbotAccessModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/mcp").RequireAuthorization();

        group.MapGet("/info", async (HttpRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var since = clock.GetUtcNow().AddDays(-30);
            var calls = db.McpCalls.Where(c => c.UserId == me.Id && c.At >= since);
            return new McpInfoDto(OAuthModule.BaseUrl(request) + "/mcp", Allowed(me), await calls.CountAsync(), await calls.SumAsync(c => (long)c.ResponseTokens));
        });

        group.MapGet("/tokens", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var tokens = await db.PersonalAccessTokens.AsNoTracking().Where(t => t.UserId == me.Id && t.RevokedAt == null)
                .OrderByDescending(t => t.CreatedAt).ToListAsync();
            return tokens.Select(Dto);
        });

        group.MapPost("/tokens", async (CreateTokenRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var allowed = Allowed(me);
            var scopes = request.Scopes is { Length: > 0 } s ? s.Distinct().ToArray() : [.. allowed.Where(x => x != TokenScopes.Admin)];
            var errors = new Dictionary<string, string[]>();
            if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 100)
            {
                errors["name"] = ["Give it a name of up to 100 characters, e.g. the chatbot it's for."];
            }

            if (scopes.Any(x => !allowed.Contains(x)) || !scopes.Contains(TokenScopes.ReadPlan))
            {
                errors["scopes"] = [$"Pick from {string.Join(", ", allowed)}; {TokenScopes.ReadPlan} is required."];
            }

            if (request.ExpiresInDays is < 1 or > 366)
            {
                errors["expiresInDays"] = ["From 1 day to a year, or none."];
            }

            if (await db.PersonalAccessTokens.CountAsync(t => t.UserId == me.Id && t.RevokedAt == null) >= MaxTokens)
            {
                errors["name"] = ["You have 20 tokens; revoke one first."];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var (row, token) = NewToken(me.OrgId, me.Id, request.Name.Trim(), scopes, request.ExpiresInDays is { } days ? clock.GetUtcNow().AddDays(days) : null);
            db.PersonalAccessTokens.Add(row);
            await db.SaveChangesAsync();
            return Results.Created($"/api/mcp/tokens/{row.Id}", new CreatedTokenDto(Dto(row), token));
        });

        group.MapDelete("/tokens/{id:guid}", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var now = clock.GetUtcNow();
            return await db.PersonalAccessTokens.Where(t => t.Id == id && t.UserId == me.Id && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now)) == 0 ? Results.NotFound() : Results.NoContent();
        });

        group.MapGet("/clients", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var clients = await db.McpClients.AsNoTracking().Where(c => c.UserId == me.Id && c.RevokedAt == null)
                .OrderByDescending(c => c.LastUsedAt ?? c.CreatedAt).ToListAsync();
            return clients.Select(c => new ConnectedClientDto(c.Id, c.Name, c.Scopes, c.CreatedAt, c.LastUsedAt));
        });

        group.MapDelete("/clients/{id:guid}", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var now = clock.GetUtcNow();
            return await db.McpClients.Where(c => c.Id == id && c.UserId == me.Id && c.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.RevokedAt, now).SetProperty(c => c.RefreshTokenHash, (string?)null)) == 0
                ? Results.NotFound()
                : Results.NoContent();
        });
    }

    /// <summary>A person may hold this many live tokens.</summary>
    public const int MaxTokens = 20;

    /// <summary>A new personal access token; the caller adds the row. The token itself is returned only here.</summary>
    public static (PersonalAccessToken Row, string Token) NewToken(Guid orgId, Guid userId, string name, IEnumerable<string> scopes, DateTimeOffset? expiresAt)
    {
        var token = McpTokens.Random(McpTokens.PatPrefix);
        return (new PersonalAccessToken
        {
            OrgId = orgId,
            UserId = userId,
            Name = name,
            TokenHash = McpTokens.Hash(token),
            Prefix = token[..(McpTokens.PatPrefix.Length + 4)],
            Scopes = [.. scopes],
            ExpiresAt = expiresAt,
        }, token);
    }

    private static string[] Allowed(Actor me) =>
        [TokenScopes.ReadPlan, TokenScopes.WriteTasks, .. me.IsManager ? [TokenScopes.ManagerViews] : Array.Empty<string>(), .. me.IsAdmin ? [TokenScopes.Admin] : Array.Empty<string>()];

    private static AccessTokenDto Dto(PersonalAccessToken t) => new(t.Id, t.Name, t.Prefix, t.Scopes, t.CreatedAt, t.ExpiresAt, t.LastUsedAt);
}
