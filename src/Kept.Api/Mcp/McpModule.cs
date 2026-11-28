using Kept.Api.Platform;

namespace Kept.Api.Mcp;

/// <summary>POST/GET /mcp: Kept's MCP endpoint.</summary>
public sealed class McpModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) => app.MapMcp("/mcp").RequireAuthorization(McpServicesModule.Policy);
}
