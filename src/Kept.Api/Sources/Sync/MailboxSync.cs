using System.Text.Json;
using Kept.Api.Sources;
using Kept.Api.Sources.Policies;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Policies;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.Sync;

/// <summary>
/// A mailbox (a person's own, with their consent, or an org shared inbox) into response-policy triggers. Only
/// threads from client senders or a policy's sender filters are fetched, as metadata. A thread waiting for our
/// reply is a signal (intake hands it to the response policies); a reply seen in a tracked thread is the same signal
/// done in the source, so Kept suggests done to the owner.
/// </summary>
public sealed class MailboxSync(KeptDbContext db, ClientResolver clients, ISignalSink sink, TimeProvider clock, Microsoft.Extensions.Options.IOptions<SourcesOptions> options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Cursor(DateTimeOffset LastSyncAt);

    public async Task SyncAsync(Connection connection, ITriggerSource source, ConnectorSession session, string mailbox, CancellationToken ct)
    {
        var shared = connection.Scope == ConnectionScope.Org;
        // Consent: a person's mailbox is only ever read through their own connection.
        if (!shared && connection.UserId is null)
        {
            throw new InvalidOperationException("A personal mailbox needs its owner.");
        }

        var now = clock.GetUtcNow();
        var cursor = session.Cursor is { } c ? JsonSerializer.Deserialize<Cursor>(c, Json) : null;
        var since = cursor is null ? now.AddDays(-options.Value.MailLookbackDays) : cursor.LastSyncAt.AddDays(-1);

        var sourceKind = shared ? TriggerSource.SharedInbox : TriggerSource.Mailbox;
        var policies = await db.ResponsePolicies.AsNoTracking().Where(p => p.Status == PolicyStatus.On && p.Source == sourceKind).ToListAsync(ct);
        var tracked = await db.TriggerThreads
            .Where(t => t.ConnectionId == connection.Id && db.TriggerEvents.Any(e => e.Id == t.TriggerEventId && e.ResolvedAt == null))
            .ToListAsync(ct);

        await clients.LoadAsync(ct);
        var filters = policies.SelectMany(p => p.SenderFilters).ToList();
        var threadIds = new List<string>();
        if (policies.Count > 0)
        {
            var senders = clients.SenderPatterns(filters);
            threadIds.AddRange((await source.FindThreadsAsync(session, senders, since, ct)).Select(t => t.ThreadId));
        }

        threadIds.AddRange(tracked.Select(t => t.ThreadId));

        // The person's other addresses: their Kept email and their other Google accounts. A reply from any is theirs.
        List<string> alsoMe = shared ? [] : await db.Users.Where(u => u.Id == connection.UserId).Select(u => u.Email!.ToLower())
            .Concat(db.Connections.Where(c => c.UserId == connection.UserId && c.Id != connection.Id && !c.IsSample && (c.Provider == Providers.Gmail || c.Provider == Providers.GoogleCalendar))
                .Select(c => c.DisplayName.ToLower()))
            .Distinct().ToListAsync(ct);

        bool IsTrigger(string email) => clients.Resolve(email).IsClient || filters.Any(f => PolicyMatch.SenderMatches(email, f));

        foreach (var threadId in threadIds.Distinct())
        {
            var messages = await source.ReadThreadAsync(session, threadId, ct);
            if (messages.Count == 0)
            {
                continue;
            }

            var state = MailThreads.Evaluate(messages, mailbox, clients.OrgDomains, IsTrigger, alsoMe);

            // A reply in a tracked thread: the signal is done in the source, so Kept suggests done to the owner.
            foreach (var link in tracked.Where(t => t.ThreadId == threadId && t.RepliedAt is null))
            {
                var trigger = await db.TriggerEvents.AsNoTracking().SingleAsync(e => e.Id == link.TriggerEventId, ct);
                if (state.LastReply is { } reply && reply.At > trigger.OccurredAt)
                {
                    await sink.UpsertAsync(new Signal
                    {
                        UserId = shared ? null : connection.UserId,
                        Provider = connection.Provider,
                        Kind = SignalKind.MessageAwaitingReply,
                        ExternalId = trigger.ExternalId,
                        ThreadId = threadId,
                        ConnectionId = connection.Id,
                        Url = trigger.Url,
                        Title = link.Subject ?? trigger.Summary ?? "",
                        Snippet = trigger.Summary,
                        Actor = new SignalActor(link.SenderName, link.SenderEmail),
                        OccurredAt = trigger.OccurredAt,
                        ResolvedInSource = true,
                        ResolvedAt = reply.At,
                        ResolvedBy = new SignalActor(reply.From.Name, reply.From.Email),
                    }, ct);
                }
            }

            if (state.Waiting && state.WaitingSince is { } first && policies.Count > 0)
            {
                var latest = messages.OrderBy(m => m.At).Last();
                var match = clients.Resolve(first.From.Email);
                var company = match.Company ?? CompanyFromDomain(first.From.Domain);
                await sink.UpsertAsync(new Signal
                {
                    UserId = shared ? null : connection.UserId,
                    Provider = connection.Provider,
                    Kind = SignalKind.MessageAwaitingReply,
                    ExternalId = first.MessageIdHeader ?? $"gmail:{connection.Id}:{threadId}:{first.Id}",
                    ThreadId = threadId,
                    ConnectionId = connection.Id,
                    Url = source.ThreadUrl(mailbox, threadId) ?? $"https://mail.google.com/mail/u/{Uri.EscapeDataString(mailbox)}/#all/{threadId}",
                    Title = first.Subject ?? "(no subject)",
                    ActionTitle = $"Reply to {first.From.FirstName} · {company}",
                    Snippet = $"{first.From.Name ?? first.From.Email} ({company}) · {first.Subject}",
                    Actor = new SignalActor(first.From.Name, first.From.Email),
                    OccurredAt = first.At,
                    LastActivityAt = latest.At,
                    Hints = new Dictionary<string, string> { [SignalHints.Tag] = "client email", [SignalHints.Company] = company },
                }, ct);
            }
        }

        session.Cursor = JsonSerializer.Serialize(new Cursor(now), Json);
    }

    /// <summary>"brightpath.com" becomes "Brightpath" when the CRM has no company name.</summary>
    private static string CompanyFromDomain(string domain)
    {
        var label = domain.Split('.')[0];
        return label.Length == 0 ? domain : char.ToUpperInvariant(label[0]) + label[1..];
    }
}
