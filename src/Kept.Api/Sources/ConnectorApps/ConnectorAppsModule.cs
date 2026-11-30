using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Api.Sources.Confluence;
using Kept.Api.Sources.GitHub;
using Kept.Api.Sources.Slack;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Security;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources.ConnectorApps;

/// <summary>Where each credential of an app comes from: "environment", "database" or null (unset).</summary>
public sealed record ConnectorAppSources(string? ClientId, string? ClientSecret, string? SigningSecret, string? BotToken = null);

/// <summary>
/// Slack's optional Kept bot, which DMs people the check-ins and alerts they chose to get in Slack.
/// <paramref name="InteractivityUrl"/>: the Interactivity request URL to paste in the Slack app.
/// <paramref name="Reachable"/>: Kept's address is public https, which Slack needs to deliver button clicks.
/// </summary>
public sealed record SlackBotView(bool HasBotToken, string InteractivityUrl, string PublicUrl, bool Reachable, IReadOnlyList<string> Scopes);

/// <summary>
/// An OAuth app as the admin sees it. Never carries a secret: only whether one is set and where from.
/// </summary>
/// <param name="RedirectUri">The redirect (callback) URL to register with the provider, as Kept will send it.</param>
/// <param name="EventsUrl">Slack: the Events API request URL. GitHub: the webhook URL.</param>
/// <param name="HasSigningSecret">Slack's signing secret or GitHub's webhook secret; null for apps without one.</param>
/// <param name="Assist">The fastest way to register it with the provider, with the values to paste.</param>
public sealed record ConnectorAppView(
    string Key,
    Localized Name,
    bool Configured,
    IReadOnlyList<string> Providers,
    string? ClientId,
    bool HasSecret,
    bool? HasSigningSecret,
    ConnectorAppSources Sources,
    string RedirectUri,
    string? EventsUrl,
    IReadOnlyList<string> Scopes,
    string Docs,
    string ConsoleUrl,
    DateTimeOffset? UpdatedAt,
    ConnectorAppAssist? Assist,
    SlackBotView? Bot = null);

/// <summary>Empty or missing clientSecret / signingSecret / botToken keeps the saved one; clientId likewise. removeBotToken drops the saved bot token.</summary>
public sealed record ConnectorAppInput(string? ClientId, string? ClientSecret, string? SigningSecret, string? BotToken = null, bool RemoveBotToken = false);

/// <summary>
/// <c>/api/connector-apps</c> (admins): the Slack app, Google Cloud OAuth client and Atlassian app the org's people
/// connect through, set up from Settings → Connections instead of env vars. A value set in the environment wins and
/// is read-only here. Saved secrets are encrypted at rest and never returned.
/// </summary>
public sealed class ConnectorAppsModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/connector-apps").RequireAuthorization();

        group.MapGet("/", async (HttpContext http, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, ConnectorAppStore store,
            IEnumerable<ConnectorApp> apps, IEnumerable<ProviderInfo> infos, IEnumerable<SourceDescriptor> descriptors, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            var views = new List<ConnectorAppView>();
            foreach (var def in ConnectorAppDefinition.All)
            {
                var providers = ProvidersOf(def.Key, infos, descriptors);
                if (providers.Count == 0) continue;
                views.Add(View(def, await store.GetAsync(def.Key, ct), http, apps, providers));
            }

            return Results.Ok(views);
        });

        group.MapPut("/{key}", async (string key, ConnectorAppInput input, HttpContext http, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db,
            ConnectorAppStore store, ISecretProtector secrets, IEnumerable<ConnectorApp> apps, IEnumerable<ProviderInfo> infos, IEnumerable<SourceDescriptor> descriptors,
            ISlackBot bot, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            if (ConnectorAppDefinition.Find(key) is not { } def) return Results.NotFound();
            // The GitHub App comes from GitHub's manifest flow, with its key and secrets: there's nothing to paste.
            if (def.FromManifest) return Results.Conflict(new { error = "useManifest", startPath = GitHubAppModule.StartPath });

            var clientId = Clean(input.ClientId);
            var clientSecret = Clean(input.ClientSecret);
            var signingSecret = Clean(input.SigningSecret);
            var botToken = Clean(input.BotToken);
            var isSlack = def == ConnectorAppDefinition.Slack;

            // The environment wins: a field set there can't be changed here, and saying so beats silently ignoring it.
            var locked = new List<string>();
            if (clientId is not null && store.Environment(def, "ClientId") is not null) locked.Add("clientId");
            if (clientSecret is not null && store.Environment(def, "ClientSecret") is not null) locked.Add("clientSecret");
            if (signingSecret is not null && def.HasSigningSecret && store.Environment(def, "SigningSecret") is not null) locked.Add("signingSecret");
            if ((botToken is not null || input.RemoveBotToken) && isSlack && store.Environment(def, "BotToken") is not null) locked.Add("botToken");
            if (locked.Count > 0) return Results.Conflict(new { error = "setByEnvironment", fields = locked });

            var errors = new Dictionary<string, string[]>();
            if (clientId is not null && (clientId.Length > ConnectorAppCredentials.MaxLength || !def.ClientIdPattern.IsMatch(clientId)))
            {
                errors["clientId"] = [def.ClientIdHint];
            }

            if (clientSecret is not null && !Plain(clientSecret)) errors["clientSecret"] = ["Paste the secret exactly as the provider shows it, without spaces."];
            if (signingSecret is not null && !def.HasSigningSecret) errors["signingSecret"] = ["Only the Slack app has a signing secret."];
            else if (signingSecret is not null && !Plain(signingSecret)) errors["signingSecret"] = ["Paste the signing secret exactly as Slack shows it, without spaces."];

            if (botToken is not null && !isSlack) errors["botToken"] = ["Only the Slack app has a bot token."];
            else if (botToken is not null && (!Plain(botToken) || !botToken.StartsWith("xoxb-", StringComparison.Ordinal)))
            {
                errors["botToken"] = ["Paste the Bot User OAuth Token from OAuth & Permissions; it starts with xoxb-."];
            }
            else if (botToken is not null)
            {
                // Checked with Slack before it is kept, so a typo shows here and not as missing DMs later.
                try { await bot.TeamOfAsync(botToken, ct); }
                catch (Exception e) when (e is SlackAuthException or SlackApiException or SlackRateLimitedException or HttpRequestException)
                {
                    errors["botToken"] = ["Slack didn't accept this bot token. Install the app to the workspace and copy the Bot User OAuth Token again."];
                }
            }

            var current = await store.GetAsync(def.Key, ct);
            if (errors.Count == 0 && clientId is null && !current.ClientId.IsSet) errors["clientId"] = ["Enter the client ID."];
            if (errors.Count == 0 && clientSecret is null && !current.ClientSecret.IsSet) errors["clientSecret"] = ["Enter the client secret."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var row = await db.ConnectorApps.FirstOrDefaultAsync(a => a.Key == def.Key, ct);
            if (row is null)
            {
                row = new ConnectorAppCredentials { OrgId = me.OrgId, Key = def.Key };
                db.ConnectorApps.Add(row);
            }

            if (clientId is not null) row.ClientId = clientId;
            if (clientSecret is not null) row.ClientSecretCiphertext = secrets.Protect(clientSecret);
            if (signingSecret is not null) row.SigningSecretCiphertext = secrets.Protect(signingSecret);
            if (botToken is not null) row.BotTokenCiphertext = secrets.Protect(botToken);
            else if (input.RemoveBotToken) row.BotTokenCiphertext = null;
            // Where Slack and people reach Kept, for links and buttons in DMs: the address the admin is using now.
            if (isSlack) row.PublicUrl = Clip(http.RequestServices.GetRequiredService<SlackDm>().PublicUrlFor(http), 300);
            row.UpdatedAt = clock.GetUtcNow();
            row.UpdatedById = me.Id;
            await db.SaveChangesAsync(ct);

            store.Forget();
            return Results.Ok(View(def, await store.GetAsync(def.Key, ct), http, apps, ProvidersOf(def.Key, infos, descriptors)));
        });

        group.MapDelete("/{key}", async (string key, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, ConnectorAppStore store, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            if (ConnectorAppDefinition.Find(key) is not { } def) return Results.NotFound();
            // Only what was saved here goes; environment values stay. People's connections stay too, and stop
            // refreshing until an app is set up again.
            await db.ConnectorApps.Where(a => a.Key == def.Key).ExecuteDeleteAsync(ct);
            // The App itself stays on GitHub until someone deletes it there; Kept forgets where it was installed.
            if (def == ConnectorAppDefinition.GitHub) await db.GitHubInstallations.ExecuteDeleteAsync(ct);
            store.Forget();
            return Results.NoContent();
        });
    }

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool Plain(string value) => value.Length <= ConnectorAppCredentials.MaxLength && !value.Any(char.IsWhiteSpace) && !value.Any(char.IsControl);

    private static List<string> ProvidersOf(string key, IEnumerable<ProviderInfo> infos, IEnumerable<SourceDescriptor> descriptors)
    {
        var registered = descriptors.Select(d => d.Provider).ToHashSet();
        return infos.GroupBy(i => i.Provider).Select(g => g.Last()).Where(i => i.App == key && registered.Contains(i.Provider)).Select(i => i.Provider).ToList();
    }

    private static SlackBotView SlackBot(HttpContext http, ResolvedApp app)
    {
        var publicUrl = http.RequestServices.GetRequiredService<SlackDm>().PublicUrlFor(http);
        return new SlackBotView(app.BotToken.IsSet, publicUrl + SlackInteractivityModule.Path, publicUrl, PublicAddress.LooksPublic(publicUrl), SlackBotScopes.All);
    }

    private static ConnectorAppView View(ConnectorAppDefinition def, ResolvedApp app, HttpContext http, IEnumerable<ConnectorApp> apps, IReadOnlyList<string> providers)
    {
        var meta = apps.LastOrDefault(a => a.Key == def.Key);
        var services = http.RequestServices;
        var baseUrl = ConnectorAppAssists.BaseUrl(http);
        var redirect = def.Key switch
        {
            "slack" => SlackOAuthModule.RedirectUri(http, services.GetRequiredService<IOptions<SlackOptions>>().Value),
            "google" => GoogleOAuthModule.RedirectUri(http, services.GetRequiredService<IOptions<GoogleOptions>>().Value),
            "atlassian" => ConfluenceOAuthModule.RedirectUri(http, services.GetRequiredService<IOptions<AtlassianOptions>>().Value),
            "github" => GitHubOAuthModule.RedirectUri(http, services.GetRequiredService<IOptions<GitHubOptions>>().Value),
            _ => baseUrl + def.CallbackPath,
        };
        if (def == ConnectorAppDefinition.GitHub) baseUrl = GitHubOAuthModule.PublicBase(http, services.GetRequiredService<IOptions<GitHubOptions>>().Value);
        return new ConnectorAppView(
            def.Key,
            meta?.Name ?? new Localized(def.Key, def.Key),
            app.Configured,
            providers,
            app.ClientId.Value,
            app.ClientSecret.IsSet,
            def.HasSigningSecret ? app.SigningSecret.IsSet : null,
            new ConnectorAppSources(app.ClientId.Source, app.ClientSecret.Source, def.HasSigningSecret ? app.SigningSecret.Source : null,
                def == ConnectorAppDefinition.Slack ? app.BotToken.Source : null),
            redirect,
            def.EventsPath is { } events ? baseUrl + events : null,
            def.Scopes,
            meta?.Docs ?? "docs/connectors/README.md",
            def.ConsoleUrl,
            app.UpdatedAt,
            ConnectorAppAssistSource.For(def.Key, http, services.GetServices<ConnectorAppAssistSource>()),
            def == ConnectorAppDefinition.Slack ? SlackBot(http, app) : null);
    }
}
