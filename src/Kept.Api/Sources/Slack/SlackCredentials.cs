using System.Text.Json;
using Kept.Core.Integrations;

namespace Kept.Api.Sources.Slack;

/// <summary>What a Slack connection stores, encrypted: the person's user token and who they are in which workspace.</summary>
public sealed record SlackCredentials(
    string AccessToken,
    string UserId,
    string TeamId,
    string Team,
    string UserName,
    string Url,
    IReadOnlyList<string> Scopes,
    string? RefreshToken = null,
    DateTimeOffset? ExpiresAt = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static SlackCredentials FromJson(string json) => JsonSerializer.Deserialize<SlackCredentials>(json, Json)!;

    public SlackCall Call => new(AccessToken, TeamId);

    /// <summary>The identity key for Events API lookups: "T0123:U0456".</summary>
    public static string IdentityKey(string teamId, string userId) => $"{teamId}:{userId}";

    /// <summary>A valid token: with token rotation on, refreshed (and saved back) shortly before it expires.</summary>
    public static async Task<SlackCredentials> AccessAsync(ConnectorSession session, ISlackClient slack, TimeProvider clock, CancellationToken ct)
    {
        var creds = FromJson(session.Credentials);
        if (creds.RefreshToken is null || creds.ExpiresAt is null || creds.ExpiresAt > clock.GetUtcNow().AddMinutes(5))
        {
            return creds;
        }

        var fresh = await slack.RefreshAsync(creds.RefreshToken, ct);
        creds = creds with
        {
            AccessToken = fresh.AccessToken,
            RefreshToken = fresh.RefreshToken ?? creds.RefreshToken,
            ExpiresAt = fresh.ExpiresInSeconds is { } s ? clock.GetUtcNow().AddSeconds(s) : null,
        };
        session.UpdateCredentials(creds.ToJson());
        return creds;
    }
}
