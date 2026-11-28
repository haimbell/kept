using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Kept.Api.Platform;
using Kept.Core.Access;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Kept.Api.Mcp;

public sealed record RegisterClientRequest(
    [property: JsonPropertyName("client_name")] string? ClientName,
    [property: JsonPropertyName("redirect_uris")] string[]? RedirectUris,
    [property: JsonPropertyName("grant_types")] string[]? GrantTypes = null,
    [property: JsonPropertyName("token_endpoint_auth_method")] string? TokenEndpointAuthMethod = null);

/// <summary>
/// Kept as the OAuth 2.1 authorization server for MCP clients (the MCP authorization spec): protected-resource and
/// authorization-server metadata, dynamic client registration (RFC 7591), the authorization-code flow with PKCE (S256
/// only, public clients), refresh-token rotation and revocation. Sign-in is the web app's own (local accounts or OIDC);
/// consent is a small server-rendered page in the user's language. Each approval is an <see cref="McpClient"/> row the
/// user sees and can revoke under Settings, Connect your chatbot.
/// </summary>
public sealed class OAuthModule : IEndpointModule
{
    private static readonly string[] DefaultScopes = [TokenScopes.ReadPlan, TokenScopes.WriteTasks, TokenScopes.ManagerViews];

    public static string BaseUrl(HttpRequest request) => $"{request.Scheme}://{request.Host}{request.PathBase}";

    public void Map(IEndpointRouteBuilder app)
    {
        IResult ResourceMetadata(HttpRequest request) => Results.Json(new Dictionary<string, object>
        {
            ["resource"] = BaseUrl(request) + "/mcp",
            ["authorization_servers"] = new[] { BaseUrl(request) },
            ["scopes_supported"] = TokenScopes.All,
            ["bearer_methods_supported"] = new[] { "header" },
            ["resource_name"] = "Kept",
        });
        app.MapGet("/.well-known/oauth-protected-resource", ResourceMetadata);
        app.MapGet("/.well-known/oauth-protected-resource/mcp", ResourceMetadata);

        IResult ServerMetadata(HttpRequest request)
        {
            var b = BaseUrl(request);
            return Results.Json(new Dictionary<string, object>
            {
                ["issuer"] = b,
                ["authorization_endpoint"] = b + "/oauth/authorize",
                ["token_endpoint"] = b + "/oauth/token",
                ["registration_endpoint"] = b + "/oauth/register",
                ["revocation_endpoint"] = b + "/oauth/revoke",
                ["response_types_supported"] = new[] { "code" },
                ["grant_types_supported"] = new[] { "authorization_code", "refresh_token" },
                ["code_challenge_methods_supported"] = new[] { "S256" },
                ["token_endpoint_auth_methods_supported"] = new[] { "none" },
                ["scopes_supported"] = TokenScopes.All,
            });
        }

        app.MapGet("/.well-known/oauth-authorization-server", ServerMetadata);
        app.MapGet("/.well-known/oauth-authorization-server/mcp", ServerMetadata);
        app.MapGet("/.well-known/openid-configuration", ServerMetadata);

        app.MapPost("/oauth/register", (RegisterClientRequest request, McpTokens tokens) =>
        {
            var uris = request.RedirectUris ?? [];
            if (uris.Length is 0 or > 10 || uris.Any(u => !IsAllowedRedirect(u)))
            {
                return OAuthError("invalid_redirect_uri", "Give one to ten redirect URIs: https, http on localhost, or an app scheme.");
            }

            if (request.TokenEndpointAuthMethod is { } method && method != "none")
            {
                return OAuthError("invalid_client_metadata", "Kept registers public clients only (token_endpoint_auth_method none, with PKCE).");
            }

            var name = string.IsNullOrWhiteSpace(request.ClientName) ? "MCP client" : request.ClientName.Trim();
            name = name.Length > 100 ? name[..100] : name;
            var registration = new ClientRegistration(WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(12)), name, uris);
            var clientId = tokens.Protect(McpTokens.ClientPrefix, "client", registration);
            return Results.Json(new Dictionary<string, object>
            {
                ["client_id"] = clientId,
                ["client_id_issued_at"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                ["client_name"] = name,
                ["redirect_uris"] = uris,
                ["grant_types"] = new[] { "authorization_code", "refresh_token" },
                ["response_types"] = new[] { "code" },
                ["token_endpoint_auth_method"] = "none",
            }, statusCode: StatusCodes.Status201Created);
        });

        app.MapGet("/oauth/authorize", async (HttpContext context, McpTokens tokens, UserManager<KeptUser> users, KeptDbContext db) =>
        {
            var q = context.Request.Query;
            var registration = tokens.Unprotect<ClientRegistration>(McpTokens.ClientPrefix, "client", q["client_id"]);
            if (registration is null)
            {
                return Page("en", "Unknown client", "<p>This chatbot isn't registered with Kept. Remove the connector and add it again.</p>", 400);
            }

            var redirect = q["redirect_uri"].ToString();
            if (string.IsNullOrEmpty(redirect) && registration.RedirectUris.Count == 1)
            {
                redirect = registration.RedirectUris[0];
            }

            if (!RedirectMatches(registration, redirect))
            {
                return Page("en", "Wrong redirect", "<p>The chatbot asked to return to an address it didn't register.</p>", 400);
            }

            var state = q["state"].ToString();
            if (q["response_type"] != "code")
            {
                return Results.Redirect(WithQuery(redirect, ("error", "unsupported_response_type"), ("state", state)));
            }

            var challenge = q["code_challenge"].ToString();
            if (string.IsNullOrEmpty(challenge) || q["code_challenge_method"] != "S256")
            {
                return Results.Redirect(WithQuery(redirect, ("error", "invalid_request"), ("error_description", "PKCE with S256 is required."), ("state", state)));
            }

            var scopes = ParseScopes(q["scope"]);
            if (scopes is null)
            {
                return Results.Redirect(WithQuery(redirect, ("error", "invalid_scope"), ("state", state)));
            }

            if (context.User.Identity?.IsAuthenticated != true)
            {
                // The sign-in cookie is SameSite=Strict, so it isn't sent on the chatbot's cross-site redirect here.
                // Hop once from our own page (now same-site); if still signed out, go to the web app's sign-in.
                var self = context.Request.Path + context.Request.QueryString;
                if (q["hop"] != "1")
                {
                    var next = WebUtility.HtmlEncode(self + (context.Request.QueryString.HasValue ? "&" : "?") + "hop=1");
                    return Results.Content($"<!doctype html><meta charset=\"utf-8\"><meta http-equiv=\"refresh\" content=\"0;url={next}\"><title>Kept</title>", "text/html");
                }

                var back = QueryHelpers.AddQueryString(context.Request.Path, q.Where(kv => kv.Key != "hop").ToDictionary(kv => kv.Key, kv => (string?)kv.Value.ToString()));
                return Results.Redirect("/login?next=" + Uri.EscapeDataString(back));
            }

            var me = await Actor.LoadAsync(context.User, users, db);
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == me.Id);
            var orgName = await db.Organisations.Where(o => o.Id == me.OrgId).Select(o => o.Name).SingleAsync();
            var ticket = tokens.Protect("", "consent",
                new ConsentTicket(registration.Id, registration.Name, registration.RedirectUris, redirect, challenge, state, scopes, me.Id), TimeSpan.FromMinutes(10));
            return ConsentPage(user.Language, registration.Name, user.DisplayName, orgName, scopes, me.IsManager, ticket);
        });

        app.MapPost("/oauth/authorize", async (HttpContext context, McpTokens tokens, UserManager<KeptUser> users, KeptDbContext db, IMemoryCache cache) =>
        {
            var form = await context.Request.ReadFormAsync();
            var ticket = tokens.Unprotect<ConsentTicket>("", "consent", form["ticket"]);
            if (ticket is null || context.User.Identity?.IsAuthenticated != true)
            {
                return Page("en", "Expired", "<p>This approval expired. Start connecting again from your chatbot.</p>", 400);
            }

            var me = await Actor.LoadAsync(context.User, users, db);
            if (me.Id != ticket.UserId)
            {
                return Page("en", "Expired", "<p>This approval was for someone else. Start connecting again from your chatbot.</p>", 400);
            }

            if (form["decision"] != "allow")
            {
                return Results.Redirect(WithQuery(ticket.RedirectUri, ("error", "access_denied"), ("state", ticket.State)));
            }

            // One grant per registered client and person; approving again revives and updates it.
            var clientKey = $"{ticket.RegistrationId}:{me.Id:N}";
            var grant = await db.McpClients.FirstOrDefaultAsync(c => c.ClientId == clientKey);
            if (grant is null)
            {
                grant = new McpClient { OrgId = me.OrgId, ClientId = clientKey, Name = ticket.ClientName, UserId = me.Id };
                db.McpClients.Add(grant);
            }

            grant.Name = ticket.ClientName;
            grant.RedirectUris = [.. ticket.RedirectUris];
            grant.Scopes = [.. ticket.Scopes];
            grant.RevokedAt = null;
            grant.RefreshTokenHash = null;
            await db.SaveChangesAsync();

            var code = tokens.Protect(McpTokens.CodePrefix, "code",
                new AuthorizationCode(Guid.NewGuid().ToString("N"), grant.Id, me.Id, me.OrgId, ticket.RegistrationId, ticket.RedirectUri, ticket.Challenge),
                McpTokens.CodeLifetime);
            return Results.Redirect(WithQuery(ticket.RedirectUri, ("code", code), ("state", ticket.State), ("iss", BaseUrl(context.Request))));
        });

        app.MapPost("/oauth/token", async (HttpContext context, McpTokens tokens, KeptDbContext db, IMemoryCache cache, TimeProvider clock) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var form = await context.Request.ReadFormAsync();
            var registration = tokens.Unprotect<ClientRegistration>(McpTokens.ClientPrefix, "client", form["client_id"]);
            if (registration is null)
            {
                return OAuthError("invalid_client", "Unknown client.", 401);
            }

            McpClient? grant;
            switch (form["grant_type"].ToString())
            {
                case "authorization_code":
                {
                    var code = tokens.Unprotect<AuthorizationCode>(McpTokens.CodePrefix, "code", form["code"]);
                    if (code is null || code.RegistrationId != registration.Id || code.RedirectUri != form["redirect_uri"].ToString())
                    {
                        return OAuthError("invalid_grant", "The code is invalid or expired.");
                    }

                    if (!Pkce(form["code_verifier"], code.Challenge))
                    {
                        return OAuthError("invalid_grant", "PKCE verification failed.");
                    }

                    // Single use: a replayed code is refused (one install; a shared cache would be needed for several).
                    if (!cache.TryGetValue("oauth-code:" + code.Nonce, out _))
                    {
                        cache.Set("oauth-code:" + code.Nonce, true, McpTokens.CodeLifetime + TimeSpan.FromMinutes(1));
                    }
                    else
                    {
                        return OAuthError("invalid_grant", "The code was already used.");
                    }

                    grant = await db.McpClients.IgnoreQueryFilters([KeptDbContext.OrgFilter])
                        .FirstOrDefaultAsync(c => c.Id == code.GrantId && c.OrgId == code.OrgId && c.UserId == code.UserId && c.RevokedAt == null);
                    break;
                }

                case "refresh_token":
                {
                    var hash = McpTokens.Hash(form["refresh_token"].ToString());
                    grant = await db.McpClients.IgnoreQueryFilters([KeptDbContext.OrgFilter])
                        .FirstOrDefaultAsync(c => c.RefreshTokenHash == hash && c.RevokedAt == null);
                    if (grant is not null && !grant.ClientId.StartsWith(registration.Id + ":", StringComparison.Ordinal))
                    {
                        grant = null;
                    }

                    break;
                }

                default:
                    return OAuthError("unsupported_grant_type", "Use authorization_code or refresh_token.");
            }

            if (grant?.UserId is null)
            {
                return OAuthError("invalid_grant", "The grant is no longer valid.");
            }

            var refresh = McpTokens.Random(McpTokens.RefreshPrefix);
            grant.RefreshTokenHash = McpTokens.Hash(refresh);
            grant.LastUsedAt = clock.GetUtcNow();
            await db.SaveChangesAsync();
            return Results.Json(new Dictionary<string, object>
            {
                ["access_token"] = tokens.IssueAccessToken(grant),
                ["token_type"] = "Bearer",
                ["expires_in"] = (int)McpTokens.AccessLifetime.TotalSeconds,
                ["refresh_token"] = refresh,
                ["scope"] = string.Join(' ', grant.Scopes),
            });
        });

        // RFC 7009: revoking either token ends the grant. Always 200.
        app.MapPost("/oauth/revoke", async (HttpContext context, McpTokens tokens, KeptDbContext db, TimeProvider clock) =>
        {
            var form = await context.Request.ReadFormAsync();
            var token = form["token"].ToString();
            var hash = McpTokens.Hash(token);
            var now = clock.GetUtcNow();
            await db.McpClients.IgnoreQueryFilters([KeptDbContext.OrgFilter]).Where(c => c.RefreshTokenHash == hash)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.RevokedAt, now).SetProperty(c => c.RefreshTokenHash, (string?)null));
            if (await tokens.ValidateAsync(token, context.RequestAborted) is { Personal: false } access)
            {
                await db.McpClients.IgnoreQueryFilters([KeptDbContext.OrgFilter]).Where(c => c.Id == access.ClientId && c.OrgId == access.OrgId)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.RevokedAt, now).SetProperty(c => c.RefreshTokenHash, (string?)null));
            }

            return Results.Ok();
        });
    }

    private sealed record ConsentTicket(
        string RegistrationId, string ClientName, IReadOnlyList<string> RedirectUris, string RedirectUri, string Challenge, string State,
        IReadOnlyList<string> Scopes, Guid UserId);

    private static IResult OAuthError(string error, string description, int status = 400) =>
        Results.Json(new Dictionary<string, string> { ["error"] = error, ["error_description"] = description }, statusCode: status);

    private static string[]? ParseScopes(string? scope)
    {
        if (string.IsNullOrWhiteSpace(scope))
        {
            return DefaultScopes;
        }

        var requested = scope.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();
        // Clients may also ask for nothing Kept knows (e.g. "openid"); ignore those, refuse only if nothing usable is left.
        var known = requested.Where(s => TokenScopes.All.Contains(s)).ToArray();
        return known.Length > 0 ? known : requested.All(s => s is "openid" or "profile" or "offline_access") ? DefaultScopes : null;
    }

    private static bool Pkce(string? verifier, string challenge)
    {
        if (string.IsNullOrEmpty(verifier) || verifier.Length is < 43 or > 128)
        {
            return false;
        }

        var computed = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(computed), Encoding.ASCII.GetBytes(challenge));
    }

    private static bool IsLoopback(Uri uri) => uri.IsLoopback || uri.Host == "localhost";

    public static bool IsAllowedRedirect(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || value.Length > 2000 || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        return uri.Scheme switch
        {
            "https" => true,
            "http" => IsLoopback(uri),
            "javascript" or "data" or "file" or "vbscript" or "blob" => false,
            // Native apps' private schemes (cursor://, vscode://).
            _ => uri.Scheme.Contains('.') || uri.Scheme.Length > 2,
        };
    }

    /// <summary>Exact match, except that a loopback redirect may use any port (RFC 8252).</summary>
    private static bool RedirectMatches(ClientRegistration registration, string redirect)
    {
        if (!Uri.TryCreate(redirect, UriKind.Absolute, out var asked))
        {
            return false;
        }

        return registration.RedirectUris.Any(r => r == redirect
            || (Uri.TryCreate(r, UriKind.Absolute, out var known) && IsLoopback(known) && IsLoopback(asked) && known.Scheme == asked.Scheme
                && known.Host == asked.Host && known.AbsolutePath == asked.AbsolutePath && known.Query == asked.Query));
    }

    private static string WithQuery(string uri, params (string Key, string? Value)[] values) =>
        QueryHelpers.AddQueryString(uri, values.Where(v => !string.IsNullOrEmpty(v.Value)).Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)));

    private static IResult Page(string language, string title, string body, int status = 200)
    {
        var dir = language == "he" ? "rtl" : "ltr";
        var html = $$"""
            <!doctype html><html lang="{{language}}" dir="{{dir}}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{WebUtility.HtmlEncode(title)}} · Kept</title>
            <style>
            body{margin:0;background:#FAFAF9;color:#18181B;font-family:Inter,system-ui,sans-serif;font-size:14px;line-height:1.5}
            .page{min-height:100vh;display:flex;flex-direction:column;align-items:center;padding:40px 16px;box-sizing:border-box}
            .brand{font-weight:700;font-size:20px;margin-block-end:28px}
            .card{background:#fff;border:1px solid #E4E4E7;border-radius:16px;padding:32px;inline-size:100%;max-inline-size:520px;box-sizing:border-box;display:flex;flex-direction:column;gap:16px}
            h1{margin:0;font-size:22px;letter-spacing:-0.01em}
            ul{margin:0;padding-inline-start:20px;display:flex;flex-direction:column;gap:6px}
            .s{font-size:13px;color:#52525B}
            .row{display:flex;flex-wrap:wrap;gap:8px;justify-content:flex-end}
            button{display:inline-flex;align-items:center;block-size:40px;padding-inline:16px;border-radius:8px;border:1px solid #D4D4D8;background:#fff;color:#18181B;font:inherit;font-weight:500;cursor:pointer}
            button.pri{background:#18181B;color:#fff;border-color:#18181B}
            </style></head><body><div class="page"><div class="brand">Kept</div><div class="card"><h1>{{WebUtility.HtmlEncode(title)}}</h1>{{body}}</div></div></body></html>
            """;
        return Results.Content(html, "text/html; charset=utf-8", Encoding.UTF8, status);
    }

    private static IResult ConsentPage(string language, string client, string person, string org, IReadOnlyList<string> scopes, bool manager, string ticket)
    {
        var he = language == "he";
        string E(string s) => WebUtility.HtmlEncode(s);
        var items = new List<string>();
        if (scopes.Contains(TokenScopes.ReadPlan))
        {
            items.Add(he ? "לקרוא את התוכנית, המשימות והחיפוש שלך" : "Read your plan, tasks and search");
        }

        if (scopes.Contains(TokenScopes.WriteTasks))
        {
            items.Add(he ? "להוסיף, להזיז ולסמן משימות בשמך" : "Add, move and mark tasks as you");
        }

        if (scopes.Contains(TokenScopes.ManagerViews) && manager)
        {
            items.Add(he ? "לראות את העומס של הצוות שלך" : "See your team's load");
        }

        if (scopes.Contains(TokenScopes.Admin))
        {
            items.Add(he ? "פעולות ניהול" : "Admin actions");
        }

        var title = he ? $"לחבר את {client} ל-Kept?" : $"Connect {client} to Kept?";
        var body = $"""
            <p class="s">{E(he ? $"{client} יפעל בשמך ({person}, {org}), עם אותן הרשאות שיש לך ב-Kept:" : $"{client} will act as you ({person}, {org}), with the permissions you have in Kept:")}</p>
            <ul>{string.Concat(items.Select(i => $"<li>{E(i)}</li>"))}</ul>
            <p class="s">{E(he ? "אפשר לנתק בכל רגע בהגדרות, תחת חיבור הצ'אטבוט." : "You can disconnect it any time in Settings, Connect your chatbot.")}</p>
            <form method="post" action="/oauth/authorize" class="row">
              <input type="hidden" name="ticket" value="{E(ticket)}">
              <button name="decision" value="deny">{E(he ? "ביטול" : "Cancel")}</button>
              <button class="pri" name="decision" value="allow">{E(he ? "לאשר" : "Allow")}</button>
            </form>
            """;
        return Page(language, title, body);
    }
}
