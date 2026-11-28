using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Access;
using Kept.Core.Organisations;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;

namespace Kept.Api.Mcp;

/// <summary>The person a tool call runs as, in their org, language and time zone.</summary>
public sealed record McpContext(Actor Me, KeptUser User, McpText Text, IReadOnlyList<string> Scopes);

/// <summary>
/// Runs one MCP tool call as the token's user: sets the org for the call's DbContext (the org query filter then applies
/// to everything the tool reads and writes), checks the scope, and logs the call (tool, client, user, estimated response
/// tokens) as the audit trail and as the chatbot load Kept adds.
/// </summary>
public sealed class McpCaller(IHttpContextAccessor http, ICurrentOrg currentOrg, KeptDbContext db, UserManager<KeptUser> users, TimeProvider clock)
{
    public async Task<McpContext> BeginAsync()
    {
        var principal = http.HttpContext?.User;
        if (principal?.Identity?.IsAuthenticated != true || principal.Identity.AuthenticationType != KeptTokenHandler.SchemeName)
        {
            throw new McpException("Not signed in.");
        }

        var me = await Actor.LoadAsync(principal, users, db);
        // Scoped to this call's DI scope; disposed with it.
        currentOrg.Use(me.OrgId);
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == me.Id);
        var zone = me.TimeZone;
        var scopes = principal.FindAll(KeptTokenHandler.ScopeClaim).Select(c => c.Value).ToList();
        return new McpContext(me, user, new McpText(user.Language, zone, clock.GetUtcNow()), scopes);
    }

    public async Task<string> RunAsync(string tool, string scope, bool write, Func<McpContext, Task<string>> work)
    {
        var context = await BeginAsync();
        string? text = null;
        var ok = false;
        try
        {
            if (!context.Scopes.Contains(scope))
            {
                throw new McpException(context.Text.T("noScope", scope));
            }

            text = await work(context);
            ok = true;
            return text;
        }
        finally
        {
            // A failed call may leave half-made changes in the context; the log row must not carry them.
            if (!ok)
            {
                db.ChangeTracker.Clear();
            }

            var principal = http.HttpContext!.User;
            db.McpCalls.Add(new McpCall
            {
                OrgId = context.Me.OrgId,
                UserId = context.Me.Id,
                ClientId = Guid.TryParse(principal.FindFirstValue(KeptTokenHandler.ClientClaim), out var client) ? client : null,
                ClientName = principal.FindFirstValue(KeptTokenHandler.ClientNameClaim) ?? "",
                Tool = tool,
                Write = write,
                Ok = ok,
                // About four characters per token: the load this response adds to the chatbot's session.
                ResponseTokens = (text?.Length ?? 0) / 4,
                At = clock.GetUtcNow(),
            });
            await db.SaveChangesAsync();
        }
    }

    public static readonly string ReadScope = TokenScopes.ReadPlan;
    public static readonly string WriteScope = TokenScopes.WriteTasks;
    public static readonly string ManagerScope = TokenScopes.ManagerViews;
}
