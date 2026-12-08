using Kept.Api.Platform;
using Microsoft.AspNetCore.Authentication;

namespace Kept.Api.Mcp;

/// <summary>The MCP server (Streamable HTTP, stateless), its bearer-token scheme and the OAuth pieces.</summary>
public sealed class McpServicesModule : IServiceModule
{
    public const string Policy = "mcp";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddMemoryCache();
        services.AddScoped<McpTokens>();
        services.AddScoped<McpCaller>();
        services.AddScoped<AgentService>();
        services.AddScoped<Routines.RoutineAgent>();
        // An extra scheme only: the web app's default (the sign-in cookie) is unchanged, and /mcp accepts only this one.
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, KeptTokenHandler>(KeptTokenHandler.SchemeName, null);
        services.AddAuthorizationBuilder().AddPolicy(Policy, p => p.AddAuthenticationSchemes(KeptTokenHandler.SchemeName).RequireAuthenticatedUser());
        services.AddMcpServer(o => o.ServerInfo = new() { Name = "Kept", Version = "1.0.0" })
            .WithHttpTransport(o => o.Stateless = true)
            .WithTools([typeof(KeptTools), typeof(Intake.IntakeTools), typeof(Routines.RoutineTools), typeof(Agents.AgentSessionTools)])
            .WithResources([typeof(KeptResources)])
            .WithPrompts([typeof(KeptPrompts)]);
    }
}
