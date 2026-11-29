using System.Text.Json;
using Kept.Core.Integrations;
using Kept.Core.Intake;

namespace Kept.Api.Sources.GitHub;

/// <summary>
/// What a GitHub connection stores, encrypted: who the person is on GitHub (id and login, to match assignees,
/// reviewers and mentions) and their user token for polling. Nothing from GitHub's content is kept here.
/// </summary>
public sealed record GitHubCredentials(
    long UserId,
    string Login,
    string? Name,
    string AccessToken,
    string? RefreshToken,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? RefreshExpiresAt)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static GitHubCredentials FromJson(string json) => JsonSerializer.Deserialize<GitHubCredentials>(json, Json)!;

    public static GitHubCredentials From(GitHubUser user, GitHubToken token, DateTimeOffset now) => new(
        user.Id, user.Login, user.Name, token.AccessToken, token.RefreshToken,
        token.ExpiresInSeconds is { } s ? now.AddSeconds(s) : null,
        token.RefreshExpiresInSeconds is { } r ? now.AddSeconds(r) : null);

    /// <summary>
    /// A valid token. Expiring user tokens are refreshed shortly before they expire; GitHub rotates the refresh token,
    /// so the new pair is saved through <paramref name="persist"/> at once: a sync that fails later must not lose the
    /// only refresh token that still works.
    /// </summary>
    public static async Task<GitHubCredentials> AccessAsync(ConnectorSession session, IGitHubClient github, GitHubAppCredentials? app, TimeProvider clock,
        Func<string, CancellationToken, Task> persist, CancellationToken ct, bool force = false)
    {
        var creds = FromJson(session.Credentials);
        var now = clock.GetUtcNow();
        if (!force && (creds.ExpiresAt is null || creds.ExpiresAt > now.AddMinutes(5)))
        {
            return creds;
        }

        if (creds.RefreshToken is null || app is null)
        {
            throw new ConnectorAuthException("The GitHub token expired. Connect GitHub again.");
        }

        GitHubToken fresh;
        try
        {
            fresh = await github.RefreshAsync(app, creds.RefreshToken, ct);
        }
        catch (GitHubAuthException e)
        {
            throw new ConnectorAuthException("GitHub refused the refresh token: " + e.Message);
        }

        creds = creds with
        {
            AccessToken = fresh.AccessToken,
            RefreshToken = fresh.RefreshToken ?? creds.RefreshToken,
            ExpiresAt = fresh.ExpiresInSeconds is { } s ? now.AddSeconds(s) : null,
            RefreshExpiresAt = fresh.RefreshExpiresInSeconds is { } r ? now.AddSeconds(r) : creds.RefreshExpiresAt,
        };
        var json = creds.ToJson();
        session.UpdateCredentials(json);
        await persist(json, ct);
        return creds;
    }
}
