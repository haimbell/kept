using System.Security.Claims;
using Kept.Api.Mcp;
using Kept.Api.Platform;
using Kept.Core.Access;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Kept.Api.Agents;

public sealed record AgentSetupDto(string Command, DateTimeOffset ExpiresAt);

/// <summary>
/// Connect Claude Code (My settings → My chatbot): one command a person pastes in a terminal to set a machine up for
/// agent reporting. The command carries only a one-time setup code (ten minutes, single use), so the shell history
/// never holds a live token. Running it creates the token (plan:read, tasks:write) and gets back a script that saves it
/// with this server's address under ~/.config/kept, connects Kept's MCP server and installs the kept-agent plugin.
/// </summary>
public sealed class AgentSetupModule : IEndpointModule
{
    public const string ExchangePath = "/api/agent-setup";
    public const string CodePrefix = "kept_setup_";
    public const string TokenName = "Claude Code agent";
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromDays(365);

    private sealed record SetupCode(string Nonce, Guid UserId, Guid OrgId);

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/mcp/agent-setup", async (HttpRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, McpTokens tokens, TimeProvider clock) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var code = tokens.Protect(CodePrefix, "agent-setup", new SetupCode(Guid.NewGuid().ToString("N"), me.Id, me.OrgId), CodeLifetime);
            // POST, so a chat app unfurling a pasted command can't use up the code (or read the token).
            var command = $"curl -fsSL -X POST {OAuthModule.BaseUrl(request)}{ExchangePath}/{code} | sh";
            return new AgentSetupDto(command, clock.GetUtcNow() + CodeLifetime);
        }).RequireAuthorization();

        app.MapPost(ExchangePath + "/{code}", async (string code, HttpContext context, KeptDbContext db, McpTokens tokens, IMemoryCache cache, TimeProvider clock) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var setup = tokens.Unprotect<SetupCode>(CodePrefix, "agent-setup", code);
            // Single use, like the OAuth code (one install; a shared cache would be needed for several).
            if (setup is null || cache.TryGetValue("agent-setup:" + setup.Nonce, out _))
            {
                return Script(Fail("This setup command has expired or was already used. Get a new one in Kept: My settings → My chatbot → Connect Claude Code."));
            }

            cache.Set("agent-setup:" + setup.Nonce, true, CodeLifetime + TimeSpan.FromMinutes(1));
            if (!await db.Users.AnyAsync(u => u.Id == setup.UserId && u.OrgId == setup.OrgId))
            {
                return Script(Fail("This setup command is no longer valid."));
            }

            if (await db.PersonalAccessTokens.IgnoreQueryFilters([KeptDbContext.OrgFilter]).CountAsync(t => t.UserId == setup.UserId && t.RevokedAt == null) >= ChatbotAccessModule.MaxTokens)
            {
                return Script(Fail($"You have {ChatbotAccessModule.MaxTokens} tokens. Revoke one in Kept (My settings → My chatbot), then get a new setup command."));
            }

            var (row, token) = ChatbotAccessModule.NewToken(setup.OrgId, setup.UserId, TokenName, [TokenScopes.ReadPlan, TokenScopes.WriteTasks], clock.GetUtcNow() + TokenLifetime);
            db.PersonalAccessTokens.Add(row);
            await db.SaveChangesAsync();
            return Script(Setup(OAuthModule.BaseUrl(context.Request), token));
        }).AllowAnonymous().DisableAntiforgery();
    }

    private static IResult Script(string text) => Results.Text(text, "text/x-shellscript; charset=utf-8");

    /// <summary>Single-quoted for sh.</summary>
    private static string Quote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static string Fail(string message) => $"""
        #!/bin/sh
        echo {Quote("Kept: " + message)} >&2
        exit 1

        """;

    /// <summary>The script the setup command runs. Every step can run again: each one is skipped or redone harmlessly.</summary>
    public static string Setup(string keptUrl, string token) => $$"""
        #!/bin/sh
        # Kept: set this machine up so Claude Code reports coding work to Kept at {{keptUrl}}.
        set -e
        kept_url={{Quote(keptUrl)}}
        kept_token={{Quote(token)}}

        umask 077
        mkdir -p "$HOME/.config/kept"
        printf '%s\n' "$kept_token" > "$HOME/.config/kept/agent-token"
        printf '%s\n' "$kept_url" > "$HOME/.config/kept/url"
        chmod 600 "$HOME/.config/kept/agent-token" "$HOME/.config/kept/url"
        echo "Kept: saved your token in ~/.config/kept/agent-token (only you can read it)."

        if ! command -v claude >/dev/null 2>&1; then
          echo "Kept: Claude Code isn't installed here. Install it, then run in Claude Code: /plugin install kept-agent@kept" >&2
          exit 1
        fi

        if claude mcp add --scope user --transport http kept "$kept_url/mcp" --header "Authorization: Bearer $kept_token" >/dev/null 2>&1; then
          echo "Kept: connected Kept's MCP server to Claude Code."
        else
          echo "Kept: Claude Code already has an MCP server named kept; left it as it is."
        fi

        claude plugin marketplace add haimbell/kept >/dev/null
        claude plugin install kept-agent@kept >/dev/null
        echo "Kept: installed the kept-agent plugin. From your next Claude Code session, agents report their work to Kept."

        """;
}
