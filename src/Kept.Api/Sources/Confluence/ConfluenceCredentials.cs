using System.Text.Json;
using System.Text.Json.Serialization;
using Kept.Core.Integrations;

namespace Kept.Api.Sources.Confluence;

/// <summary>Workspace-level Atlassian app (Atlassian__ClientId, Atlassian__ClientSecret, optional Atlassian__RedirectUri).</summary>
public sealed class AtlassianOptions
{
    public const string Section = "Atlassian";

    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }

    /// <summary>Override when the public URL differs from what the app sees; default {scheme}://{host}/api/connections/confluence/callback.</summary>
    public string? RedirectUri { get; set; }

    /// <summary>Longest a sync waits on one 429 before giving up until the next run (seconds).</summary>
    public int MaxRetryWaitSeconds { get; set; } = 30;

    public bool Enabled => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}

/// <summary>
/// What a Confluence connection stores, encrypted: the person's account, the tokens, the sites the grant covers and
/// the one they picked. Nothing from Confluence's content is kept here.
/// </summary>
public sealed record ConfluenceCredentials(
    string AccountId,
    string? Email,
    string Name,
    string RefreshToken,
    string? AccessToken,
    DateTimeOffset? AccessTokenExpiresAt,
    IReadOnlyList<string> Scopes,
    IReadOnlyList<AtlassianSite> Sites,
    string? SiteId,
    string? TimeZone = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [JsonIgnore]
    public AtlassianSite? Site => Sites.FirstOrDefault(s => s.Id == SiteId);

    [JsonIgnore]
    public ConfluenceSiteRef? SiteRef => Site is { } s ? new ConfluenceSiteRef(s.Id, s.Url.TrimEnd('/')) : null;

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static ConfluenceCredentials FromJson(string json) => JsonSerializer.Deserialize<ConfluenceCredentials>(json, Json)!;

    /// <summary>"acme.atlassian.net · maya@acme.com": what the person sees on their connection.</summary>
    [JsonIgnore]
    public string DisplayName => Site is { } s
        ? $"{(Uri.TryCreate(s.Url, UriKind.Absolute, out var u) ? u.Host : s.Name)} · {Email ?? Name}"
        : Email ?? Name;

    /// <summary>
    /// A valid access token. When it is about to expire it is refreshed; Atlassian rotates the refresh token on every
    /// refresh, so the new pair is saved through <paramref name="persist"/> straight away, not at the end of the sync:
    /// a sync that fails later must not lose the only refresh token that still works.
    /// </summary>
    public static async Task<(ConfluenceCredentials Credentials, string AccessToken)> AccessAsync(
        ConnectorSession session, IConfluenceClient client, TimeProvider clock, Func<string, CancellationToken, Task> persist, CancellationToken ct, bool force = false)
    {
        var creds = FromJson(session.Credentials);
        var now = clock.GetUtcNow();
        if (!force && creds.AccessToken is { } token && creds.AccessTokenExpiresAt > now.AddMinutes(2))
        {
            return (creds, token);
        }

        AtlassianToken fresh;
        try
        {
            fresh = await client.RefreshAsync(creds.RefreshToken, ct);
        }
        catch (AtlassianAuthException e)
        {
            throw new Kept.Core.Intake.ConnectorAuthException("Confluence refused the refresh token: " + e.Message);
        }

        creds = creds with
        {
            AccessToken = fresh.AccessToken,
            AccessTokenExpiresAt = now.AddSeconds(fresh.ExpiresInSeconds),
            RefreshToken = fresh.RefreshToken ?? creds.RefreshToken,
        };
        var json = creds.ToJson();
        session.UpdateCredentials(json);
        await persist(json, ct);
        return (creds, fresh.AccessToken);
    }
}
