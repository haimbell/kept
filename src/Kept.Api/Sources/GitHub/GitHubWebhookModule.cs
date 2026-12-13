using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kept.Api.Intake;
using Kept.Api.Platform;
using Kept.Api.Sources.ConnectorApps;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Organisations;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.GitHub;

/// <summary>
/// <c>POST /api/hooks/github</c>: the GitHub App's webhooks. Every delivery is verified first: HMAC-SHA256 of the raw
/// body with the App's webhook secret, compared in constant time with <c>X-Hub-Signature-256</c>; unsigned or wrongly
/// signed deliveries are refused before anything is read. Then:
/// <list type="bullet">
/// <item>installation and installation_repositories keep track of where the App is installed.</item>
/// <item>issues, pull_request, pull_request_review, issue_comment and pull_request_review_comment become signals for
/// the Kept people they concern (matched by their connected GitHub id or login; anyone else is ignored), and a close,
/// merge or submitted review marks theirs done in the source. A merge, or an issue closed as completed, closes their
/// tasks on it; anything else done in GitHub only suggests done (#192). A close or merge does the same for open tasks
/// tied to the issue or PR by a link made in Kept (<see cref="GitHubLinkedWork"/>).</item>
/// </list>
/// Without a reachable URL nothing arrives here and each person's connection polls instead.
/// </summary>
public sealed class GitHubWebhookModule : IEndpointModule
{
    public const string Path = "/api/hooks/github";
    private const int MaxBodyBytes = 2 * 1024 * 1024;

    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost(Path, async (HttpRequest request, KeptDbContext db, ConnectorAppStore apps, ICurrentOrg currentOrg, IServiceProvider services,
            TimeProvider clock, ILogger<GitHubWebhookModule> log, CancellationToken ct) =>
        {
            if (request.ContentLength > MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer, ct);
            if (buffer.Length > MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var body = buffer.ToArray();

            // The delivery names no Kept org until it is verified: the environment's secret, else a saved App's.
            var signature = request.Headers["X-Hub-Signature-256"].ToString();
            var target = request.Headers["X-GitHub-Hook-Installation-Target-Type"].ToString() == "integration"
                ? request.Headers["X-GitHub-Hook-Installation-Target-ID"].ToString()
                : null;
            if (string.IsNullOrEmpty(signature)) return Results.Unauthorized();
            var candidates = await apps.GitHubWebhookSecretsAsync(target, ct);
            var match = candidates.FirstOrDefault(c => Verify(c.Secret, signature, body));
            if (match.Secret is null) return Results.Unauthorized();

            JsonDocument doc;
            try { doc = JsonDocument.Parse(body); }
            catch (JsonException) { return Results.BadRequest(); }

            using (doc)
            {
                var root = doc.RootElement;
                var eventName = request.Headers["X-GitHub-Event"].ToString();
                if (eventName == "ping") return Results.Ok();

                var installation = GitHubJson.Obj(root, "installation") is { } inst ? GitHubJson.Installation(inst) : null;
                var org = match.OrgId ?? await OrgOfAsync(db, installation?.Id, ct);
                if (org is null)
                {
                    log.LogInformation("GitHub {Event} for installation {Installation}: no Kept org to give it to", eventName, installation?.Id);
                    return Results.Ok();
                }

                using var _ = currentOrg.Use(org.Value);
                var installations = services.GetRequiredService<GitHubInstallations>();
                switch (eventName)
                {
                    case "installation" when installation is not null:
                        var action = GitHubJson.Str(root, "action");
                        if (action == "deleted") await installations.RemoveAsync(installation.Id, ct);
                        else if (action is "suspend" or "unsuspend") await installations.SuspendAsync(installation.Id, action == "suspend", ct);
                        else await installations.UpsertAsync(installation, action == "created" ? Repos(root, "repositories") : null, ct);
                        return Results.Ok();
                    case "installation_repositories" when installation is not null:
                        await installations.RepositoriesChangedAsync(installation, Repos(root, "repositories_added"), Repos(root, "repositories_removed"), ct);
                        return Results.Ok();
                }

                var effects = GitHubEvents.Map(eventName, root, clock.GetUtcNow());
                if (effects.Count > 0)
                {
                    await services.GetRequiredService<GitHubWebhookIntake>().ApplyAsync(effects, ct);
                }

                return Results.Ok();
            }
        }).AllowAnonymous();

    /// <summary>"sha256=" + the lower-case hex HMAC-SHA256 of the raw body, compared in constant time.</summary>
    public static bool Verify(string secret, string? signature, byte[] body)
    {
        if (string.IsNullOrEmpty(secret) || signature is null || !signature.StartsWith("sha256=", StringComparison.Ordinal) || signature.Length != 7 + 64)
        {
            return false;
        }

        var expected = Encoding.ASCII.GetBytes(Sign(secret, body));
        return CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(signature.ToLowerInvariant()));
    }

    public static string Sign(string secret, byte[] body) => "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));

    private static List<string> Repos(JsonElement root, string name) =>
        [.. GitHubJson.Arr(root, name).Select(r => GitHubJson.Str(r, "full_name")).OfType<string>()];

    /// <summary>With the environment's App (any org): the org that holds the installation, else the only org there is.</summary>
    private static async Task<Guid?> OrgOfAsync(KeptDbContext db, long? installationId, CancellationToken ct)
    {
        if (installationId is { } id
            && await db.GitHubInstallations.IgnoreQueryFilters([KeptDbContext.OrgFilter]).AsNoTracking().Where(i => i.InstallationId == id)
                .Select(i => (Guid?)i.OrgId).FirstOrDefaultAsync(ct) is { } org)
        {
            return org;
        }

        var orgs = await db.Organisations.AsNoTracking().Select(o => o.Id).Take(2).ToListAsync(ct);
        return orgs.Count == 1 ? orgs[0] : null;
    }
}

/// <summary>
/// Applies webhook effects in the current org: finds the Kept people the targets are (an active GitHub connection
/// with that GitHub id, or that login for a mention) and hands their signals to the intake sink, the same path a
/// sync takes. A target nobody in Kept connected is ignored.
/// </summary>
public sealed class GitHubWebhookIntake(KeptDbContext db, ISignalSink sink, GitHubLinkedWork linked, ILogger<GitHubWebhookIntake> log)
{
    private sealed record Person(Guid UserId, Guid ConnectionId, string ExternalUserId, string? Login);

    public async Task<int> ApplyAsync(IReadOnlyList<GitHubEffect> effects, CancellationToken ct)
    {
        var targets = effects.Select(e => e switch
        {
            GitHubEmit x => x.Target,
            GitHubResolve x => x.Target,
            GitHubAnswered x => x.Target,
            _ => null,
        }).OfType<GitHubTarget>().ToList();
        var people = await PeopleAsync(targets, ct);
        Person? Find(GitHubTarget t) => t.Id is { } id
            ? people.FirstOrDefault(p => p.ExternalUserId == id.ToString(CultureInfo.InvariantCulture))
            : people.FirstOrDefault(p => string.Equals(p.Login, t.Login, StringComparison.OrdinalIgnoreCase));

        var count = 0;
        foreach (var effect in effects)
        {
            try
            {
                switch (effect)
                {
                    case GitHubEmit e when Find(e.Target) is { } p:
                        await sink.UpsertAsync(e.Signal with { UserId = p.UserId, ConnectionId = p.ConnectionId }, ct);
                        count++;
                        break;
                    case GitHubResolve r when Find(r.Target) is { } p:
                        count += await ResolveAsync(db.IncomingSignals.Where(s => s.UserId == p.UserId && s.ExternalId == r.ExternalId), r.At, r.By, ct);
                        break;
                    case GitHubAnswered a when Find(a.Target) is { } p:
                        var prefix = GitHubIds.Mention + a.Thread + ":";
                        count += await ResolveAsync(db.IncomingSignals.Where(s => s.UserId == p.UserId && s.ThreadId == a.Thread && s.ExternalId.StartsWith(prefix) && s.OccurredAt < a.At),
                            a.At, GitHubSignals.Actor(new GitHubUser(0, p.Login ?? a.Target.Login)), ct);
                        break;
                    case GitHubResolveThread t:
                        count += await ResolveAsync(db.IncomingSignals.Where(s => s.ThreadId == t.Thread), t.At, t.By, ct, t.ClosedAs);
                        // Tasks tied to it by a link made in Kept (an agent, add_task, an agent's PR) with no signal of their own on it.
                        foreach (var done in await linked.DoneAsync(await linked.ForThreadAsync(t.Thread, null, ct), t.At, t.By, t.ClosedAs, t.Title, ct))
                        {
                            await sink.UpsertAsync(done, ct);
                            count++;
                        }

                        break;
                }
            }
            catch (ArgumentException e)
            {
                log.LogWarning(e, "Skipped a GitHub signal");
            }
        }

        return count;
    }

    private async Task<int> ResolveAsync(IQueryable<IncomingSignal> query, DateTimeOffset at, SignalActor? by, CancellationToken ct, string? closedAs = null)
    {
        var open = await query.AsNoTracking().Where(s => s.Provider == SignalProviders.GitHub && !s.ResolvedInSource).Take(200).ToListAsync(ct);
        foreach (var row in open)
        {
            await sink.UpsertAsync(GitHubSignals.Resolved(IntakeService.ToSignal(row), at, by, closedAs), ct);
        }

        return open.Count;
    }

    private async Task<List<Person>> PeopleAsync(IReadOnlyList<GitHubTarget> targets, CancellationToken ct)
    {
        if (targets.Count == 0) return [];
        var ids = targets.Where(t => t.Id is not null).Select(t => t.Id!.Value.ToString(CultureInfo.InvariantCulture)).Distinct().ToList();
        var logins = targets.Where(t => t.Id is null).Select(t => t.Login.ToLowerInvariant()).Distinct().ToList();
        return await db.ExternalIdentities.AsNoTracking()
            .Where(i => i.Provider == SignalProviders.GitHub && (ids.Contains(i.ExternalUserId) || (i.Login != null && logins.Contains(i.Login.ToLower()))))
            .Join(db.Connections.AsNoTracking().Where(c => c.Provider == SignalProviders.GitHub && c.Status == ConnectionStatus.Active),
                i => (Guid?)i.UserId, c => c.UserId, (i, c) => new Person(i.UserId, c.Id, i.ExternalUserId, i.Login))
            .ToListAsync(ct);
    }
}
