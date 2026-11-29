using System.Text.Json;
using Kept.Api.Notifications;
using Kept.Api.Platform;
using Kept.Api.Sources.ConnectorApps;
using Kept.Core.Intake;
using Kept.Core.Organisations;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.Slack;

/// <summary>
/// <c>POST /api/hooks/slack/interactivity</c>: a click on a check-in's button in Kept's Slack DM. Verified like the
/// Events API (the app's signing secret, v0 HMAC-SHA256, timestamp within five minutes) before anything is read. The
/// button carries the check-in's single-use token; the click counts only when the Slack user who clicked is the person
/// the check-in is for (their own Slack connection's identity), in the org whose secret signed it. The answer runs the
/// task action and the DM is updated to what happened ("✓ Started 09:32"). Always 200 to Slack once verified, so a
/// stale or foreign click is simply ignored.
/// </summary>
public sealed class SlackInteractivityModule : IEndpointModule
{
    public const string Path = "/api/hooks/slack/interactivity";
    private const int MaxBodyBytes = 64 * 1024;

    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost(Path, async (HttpRequest request, KeptDbContext db, ConnectorAppStore apps, IServiceScopeFactory scopes, TimeProvider clock,
            ILogger<SlackInteractivityModule> log, CancellationToken ct) =>
        {
            if (request.ContentLength > MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer, ct);
            if (buffer.Length > MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var body = buffer.ToArray();

            var timestamp = request.Headers["X-Slack-Request-Timestamp"].ToString();
            var signature = request.Headers["X-Slack-Signature"].ToString();
            var match = (await apps.SlackSigningSecretsAsync(ct)).FirstOrDefault(c => SlackEventsModule.Verify(c.Secret, timestamp, signature, body, clock.GetUtcNow()));
            if (match.Secret is null)
            {
                return Results.Unauthorized();
            }

            if (Parse(body) is not { } click)
            {
                return Results.Ok();
            }

            var hash = CheckInService.Hash(click.Token);
            var found = await db.CheckIns.IgnoreQueryFilters([KeptDbContext.OrgFilter]).AsNoTracking()
                .Where(c => c.TokenHash == hash && (match.OrgId == null || c.OrgId == match.OrgId))
                .Select(c => new { c.Id, c.OrgId, c.UserId }).SingleOrDefaultAsync(ct);
            var key = SlackCredentials.IdentityKey(click.Team, click.User);
            if (found is null || !await db.ExternalIdentities.IgnoreQueryFilters([KeptDbContext.OrgFilter])
                    .AnyAsync(i => i.OrgId == found.OrgId && i.UserId == found.UserId && i.Provider == SignalProviders.Slack && i.ExternalUserId == key, ct))
            {
                log.LogInformation("Ignored a Slack check-in click that matches no check-in of the clicking person");
                return Results.Ok();
            }

            // Slack wants its 200 within three seconds and the answer replans. It runs in its own scope, so it can finish
            // after the reply; usually it is done well before.
            var answer = AnswerAsync(scopes, found.OrgId, found.Id, click.Action, log);
            await Task.WhenAny(answer, Task.Delay(AnswerBudget, CancellationToken.None));
            return Results.Ok();
        }).AllowAnonymous();

    private static readonly TimeSpan AnswerBudget = TimeSpan.FromMilliseconds(2500);

    private static async Task AnswerAsync(IServiceScopeFactory scopes, Guid orgId, Guid checkInId, string action, ILogger log)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            using var _ = scope.ServiceProvider.GetRequiredService<ICurrentOrg>().Use(orgId);
            await scope.ServiceProvider.GetRequiredService<CheckInService>().AnswerAsync(checkInId, action, "slack", CancellationToken.None);
        }
        catch (Exception e)
        {
            log.LogWarning(e, "A Slack check-in answer failed");
        }
    }

    /// <summary>A Kept button click from Slack's form-encoded <c>payload</c>: who clicked, in which workspace, which answer and its token.</summary>
    public sealed record Click(string User, string Team, string Action, string Token);

    public static Click? Parse(byte[] body)
    {
        var form = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(System.Text.Encoding.UTF8.GetString(body));
        if (!form.TryGetValue("payload", out var raw) || raw.ToString() is not { Length: > 0 } json)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (Str(root, "type") != "block_actions" || !root.TryGetProperty("user", out var user) || !root.TryGetProperty("actions", out var actions)
                || actions.ValueKind != JsonValueKind.Array || actions.GetArrayLength() == 0)
            {
                return null;
            }

            var team = root.TryGetProperty("team", out var t) && Str(t, "id") is { } teamId ? teamId : Str(user, "team_id");
            var first = actions[0];
            var actionId = Str(first, "action_id");
            // "kept:open" is a link button: Slack opens Kept itself and only tells us it was clicked.
            if (Str(user, "id") is not { } userId || team is null || actionId is null || !actionId.StartsWith("kept:", StringComparison.Ordinal)
                || actionId == "kept:open" || Str(first, "value") is not { Length: > 0 } token)
            {
                return null;
            }

            return new Click(userId, team, actionId["kept:".Length..], token);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
