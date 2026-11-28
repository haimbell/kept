using Kept.Core.Organisations;

namespace Kept.Core.Access;

/// <summary>
/// One MCP tool call: who, through which client, which tool, and the estimated tokens of the response. It is the audit
/// trail of writes through MCP, and shows the load Kept adds to people's chatbot sessions (billed to their chatbot).
/// </summary>
public sealed class McpCall : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }

    /// <summary>The OAuth client grant (<see cref="McpClient.Id"/>) or personal access token id.</summary>
    public Guid? ClientId { get; init; }
    public required string ClientName { get; init; }
    public required string Tool { get; init; }
    public bool Write { get; init; }
    public bool Ok { get; init; }
    public int ResponseTokens { get; init; }
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
}
