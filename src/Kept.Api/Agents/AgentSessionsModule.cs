using System.Security.Claims;
using Kept.Api.Mcp;
using Kept.Api.Platform;
using Kept.Core.Access;
using Kept.Core.Organisations;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace Kept.Api.Agents;

public sealed class AgentSessionsServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration) => services.AddScoped<AgentSessionService>();
}

/// <summary>
/// POST /api/agent-sessions/heartbeat: the Claude Code hook saying the agent on this repo and branch is still at it.
/// A personal token (or an MCP access token) with tasks:write; only repo and branch are sent, never prompts or code.
/// 204 when a run is open there, 404 when not (the hook ignores both).
/// </summary>
public sealed class AgentSessionsModule : IEndpointModule
{
    public const string HeartbeatPath = "/api/agent-sessions/heartbeat";

    public sealed record HeartbeatRequest(string? Repo, string? Branch);

    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost(HeartbeatPath, async (HeartbeatRequest request, ClaimsPrincipal principal, ICurrentOrg currentOrg, UserManager<KeptUser> users,
            KeptDbContext db, AgentSessionService sessions) =>
        {
            if (!principal.FindAll(KeptTokenHandler.ScopeClaim).Any(s => s.Value == TokenScopes.WriteTasks))
            {
                return Results.Forbid();
            }

            // A token caller isn't given an org by the cookie middleware: set it, as the MCP calls do.
            var me = await Actor.LoadAsync(principal, users, db);
            currentOrg.Use(me.OrgId);
            return await sessions.HeartbeatAsync(me, request.Repo ?? "", request.Branch ?? "") ? Results.NoContent() : Results.NotFound();
        }).RequireAuthorization(McpServicesModule.Policy);
}
