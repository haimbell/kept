using System.Text.Json;
using Kept.Core.Integrations;

namespace Kept.Api.Sources.Google;

/// <summary>What a Google connection stores, encrypted: the account, the granted scopes and the tokens.</summary>
public sealed record GoogleCredentials(string Email, string RefreshToken, string? AccessToken, DateTimeOffset? AccessTokenExpiresAt, IReadOnlyList<string> Scopes)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static GoogleCredentials FromJson(string json) => JsonSerializer.Deserialize<GoogleCredentials>(json, Json)!;

    /// <summary>A valid access token for the session, refreshed (and saved back) when it is about to expire.</summary>
    public static async Task<(GoogleCredentials Credentials, string AccessToken)> AccessAsync(ConnectorSession session, IGoogleClient google, TimeProvider clock, CancellationToken ct)
    {
        var creds = FromJson(session.Credentials);
        var now = clock.GetUtcNow();
        if (creds.AccessToken is { } token && creds.AccessTokenExpiresAt > now.AddMinutes(2))
        {
            return (creds, token);
        }

        var fresh = await google.RefreshAsync(creds.RefreshToken, ct);
        creds = creds with
        {
            AccessToken = fresh.AccessToken,
            AccessTokenExpiresAt = now.AddSeconds(fresh.ExpiresInSeconds),
            RefreshToken = fresh.RefreshToken ?? creds.RefreshToken,
        };
        session.UpdateCredentials(creds.ToJson());
        return (creds, fresh.AccessToken);
    }
}
