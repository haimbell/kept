using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kept.Api.Platform;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Kept.Api.Sources.ConnectorApps;

namespace Kept.Api.Sources.Slack;

/// <summary>
/// <c>POST /api/hooks/slack/events</c>: Slack's Events API, for near-real-time signals. Every request is verified with
/// the app's signing secret (v0 HMAC-SHA256 of "v0:{timestamp}:{body}", timestamp within five minutes) before
/// anything is read. An event is only a nudge: it moves the sync of the people it concerns (the authorized user, the
/// sender, anyone mentioned) to now, and the person's own token then reads what changed. A message in a DM or group
/// DM also keeps that conversation's id (and nothing else) on each Slack connection in the workspace, so the next
/// sync of the people in it reads just that DM first instead of waiting for its round; Slack names only one of the
/// people the event is for, and a connection not in the DM skips the id. Nothing else in the event is stored.
/// tokens_revoked marks those connections as needing a reconnect.
/// </summary>
public sealed class SlackEventsModule : IEndpointModule
{
    public const string Path = "/api/hooks/slack/events";
    private const int MaxBodyBytes = 256 * 1024;
    private static readonly TimeSpan MaxSkew = TimeSpan.FromMinutes(5);

    /// <summary>A nudged sync runs this soon, so a burst of messages makes one sync, not one per message.</summary>
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(20);

    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost(Path, async (HttpRequest request, KeptDbContext db, ConnectorAppStore apps, TimeProvider clock, CancellationToken ct) =>
        {
            if (request.ContentLength > MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer, ct);
            if (buffer.Length > MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var body = buffer.ToArray();

            var now = clock.GetUtcNow();
            // The request names no org until it is verified: the environment's secret, else any org's saved Slack app.
            var timestamp = request.Headers["X-Slack-Request-Timestamp"].ToString();
            var signature = request.Headers["X-Slack-Signature"].ToString();
            var candidates = await apps.SlackSigningSecretsAsync(ct);
            var match = candidates.FirstOrDefault(c => Verify(c.Secret, timestamp, signature, body, now));
            if (match.Secret is null)
            {
                return Results.Unauthorized();
            }

            var org = match.OrgId;

            JsonDocument doc;
            try { doc = JsonDocument.Parse(body); }
            catch (JsonException) { return Results.BadRequest(); }

            using (doc)
            {
                var root = doc.RootElement;
                var type = Str(root, "type");
                if (type == "url_verification")
                {
                    return Results.Ok(new { challenge = Str(root, "challenge") });
                }

                if (type != "event_callback" || Str(root, "team_id") is not { Length: > 0 } team || !root.TryGetProperty("event", out var ev))
                {
                    return Results.Ok();
                }

                var kind = Str(ev, "type");
                if (kind == "tokens_revoked")
                {
                    var revoked = ev.TryGetProperty("tokens", out var tokens) && tokens.TryGetProperty("oauth", out var oauth) && oauth.ValueKind == JsonValueKind.Array
                        ? oauth.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToList()
                        : [];
                    var revokedConnections = await ConnectionsOfAsync(db, org, team, revoked, ct);
                    await db.Connections.IgnoreQueryFilters([KeptDbContext.OrgFilter]).Where(c => revokedConnections.Contains(c.Id))
                        .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, ConnectionStatus.NeedsAttention), ct);
                    return Results.Ok();
                }

                var people = new HashSet<string>(StringComparer.Ordinal);
                if (root.TryGetProperty("authorizations", out var auths) && auths.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in auths.EnumerateArray())
                    {
                        if (Str(a, "user_id") is { } u) people.Add(u);
                    }
                }

                if (Str(ev, "user") is { } sender) people.Add(sender);
                foreach (var mentioned in SlackText.MentionedUsers(Str(ev, "text")).Take(50)) people.Add(mentioned);
                // Edits and thread replies carry the message inside.
                if (ev.TryGetProperty("message", out var inner) && inner.ValueKind == JsonValueKind.Object)
                {
                    if (Str(inner, "user") is { } u) people.Add(u);
                    foreach (var mentioned in SlackText.MentionedUsers(Str(inner, "text")).Take(50)) people.Add(mentioned);
                }

                if (kind == "message" && Str(ev, "channel_type") is "im" or "mpim" && Str(ev, "channel") is { Length: > 0 and <= 40 } dm && dm.All(char.IsAsciiLetterOrDigit))
                {
                    await PendingReadAsync(db, org, team, dm, ct);
                }

                var connections = await ConnectionsOfAsync(db, org, team, people, ct);
                if (connections.Count > 0)
                {
                    var keys = connections.Select(JobLease.SyncKey).ToList();
                    var soon = now + Debounce;
                    // Only ever earlier: a sync already due sooner stays as it is; a job backing off after errors is left alone.
                    await db.JobLeases.IgnoreQueryFilters([KeptDbContext.OrgFilter])
                        .Where(j => keys.Contains(j.Key) && j.NextRunAt > soon && j.Failures == 0)
                        .ExecuteUpdateAsync(s => s.SetProperty(j => j.NextRunAt, soon), ct);
                }

                return Results.Ok();
            }
        }).AllowAnonymous();

    /// <summary>Slack's v0 signature over "v0:{timestamp}:{body}", with a fresh timestamp (replays older than five minutes fail).</summary>
    public static bool Verify(string secret, string? timestamp, string? signature, byte[] body, DateTimeOffset now)
    {
        if (!long.TryParse(timestamp, out var ts) || signature is null || !signature.StartsWith("v0=", StringComparison.Ordinal))
        {
            return false;
        }

        if ((now - DateTimeOffset.FromUnixTimeSeconds(ts)).Duration() > MaxSkew)
        {
            return false;
        }

        var basestring = Encoding.UTF8.GetBytes($"v0:{timestamp}:").Concat(body).ToArray();
        var expected = "v0=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), basestring));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(signature));
    }

    public static string Sign(string secret, long timestamp, byte[] body) =>
        "v0=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"v0:{timestamp}:").Concat(body).ToArray()));

    /// <summary>The Slack connections of these Slack users in this workspace: in any org (environment secret) or only in the org whose saved app signed the request.</summary>
    private static async Task<List<Guid>> ConnectionsOfAsync(KeptDbContext db, Guid? org, string team, IEnumerable<string> slackUsers, CancellationToken ct)
    {
        var keys = slackUsers.Select(u => SlackCredentials.IdentityKey(team, u)).Distinct().ToList();
        if (keys.Count == 0)
        {
            return [];
        }

        var identities = db.ExternalIdentities.IgnoreQueryFilters([KeptDbContext.OrgFilter])
            .Where(i => i.Provider == SignalProviders.Slack && keys.Contains(i.ExternalUserId));
        return await db.Connections.IgnoreQueryFilters([KeptDbContext.OrgFilter])
            .Where(c => c.Provider == SignalProviders.Slack && c.Status == ConnectionStatus.Active && (org == null || c.OrgId == org)
                && identities.Any(i => i.UserId == c.UserId && i.OrgId == c.OrgId))
            .Select(c => c.Id).ToListAsync(ct);
    }

    /// <summary>
    /// Adds the DM to the pending reads of every active Slack connection in the workspace (once each; a full list
    /// takes no more, and the round still finds it). Appended in one statement, so a sync running meanwhile loses none.
    /// </summary>
    private static async Task PendingReadAsync(KeptDbContext db, Guid? org, string team, string dm, CancellationToken ct)
    {
        var prefix = team + ":";
        var identities = db.ExternalIdentities.IgnoreQueryFilters([KeptDbContext.OrgFilter])
            .Where(i => i.Provider == SignalProviders.Slack && i.ExternalUserId.StartsWith(prefix));
        var room = Connection.PendingReadsMaxLength - dm.Length - 1;
        await db.Connections.IgnoreQueryFilters([KeptDbContext.OrgFilter])
            .Where(c => c.Provider == SignalProviders.Slack && c.Status == ConnectionStatus.Active && (org == null || c.OrgId == org)
                && identities.Any(i => i.UserId == c.UserId && i.OrgId == c.OrgId)
                && (c.PendingReads == null || (!("," + c.PendingReads + ",").Contains("," + dm + ",") && c.PendingReads.Length <= room)))
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.PendingReads, c => c.PendingReads == null ? dm : c.PendingReads + "," + dm), ct);
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
