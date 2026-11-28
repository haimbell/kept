using Kept.Core.Organisations;

namespace Kept.Core.Access;

/// <summary>An OAuth client of the MCP server (Claude, ChatGPT, Cursor…).</summary>
public sealed class McpClient : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public required string ClientId { get; init; }
    public required string Name { get; set; }
    public List<string> RedirectUris { get; set; } = [];

    /// <summary>The user it acts for, once authorised.</summary>
    public Guid? UserId { get; set; }
    public List<string> Scopes { get; set; } = [];

    /// <summary>SHA-256 (hex) of the current refresh token; rotated on every use, so a replayed one is refused.</summary>
    public string? RefreshTokenHash { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>A personal access token for clients without OAuth. Only a hash is stored.</summary>
public sealed class PersonalAccessToken : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }
    public required string Name { get; set; }

    /// <summary>SHA-256 of the token, hex.</summary>
    public required string TokenHash { get; init; }

    /// <summary>The first characters, to tell tokens apart in the UI.</summary>
    public required string Prefix { get; init; }
    public List<string> Scopes { get; set; } = [];
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public static class TokenScopes
{
    public const string ReadPlan = "plan:read";
    public const string WriteTasks = "tasks:write";
    public const string ManagerViews = "manager";
    public const string Admin = "admin";

    public static readonly string[] All = [ReadPlan, WriteTasks, ManagerViews, Admin];
}
