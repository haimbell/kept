using System.Text.Json;
using Kept.Api.Sources.Policies;
using Kept.Core.Alerts;
using Kept.Core.Integrations;
using Kept.Core.Policies;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.Sync;

/// <summary>
/// A mailbox (a person's own, with their consent, or an org shared inbox) into response-policy triggers. Only
/// threads from client senders or a policy's sender filters are fetched, as metadata. A thread waiting for our
/// reply raises a trigger; a reply seen in a tracked thread makes Kept suggest done to the owner.
/// </summary>
public sealed class MailboxSync(KeptDbContext db, ClientResolver clients, TriggerService triggers, PolicyPeople people, TimeProvider clock, Microsoft.Extensions.Options.IOptions<SourcesOptions> options)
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
        var orgUsers = await db.Users.AsNoTracking().Where(u => u.OrgId == db.CurrentOrgId && u.Email != null).ToDictionaryAsync(u => u.Email!.ToLowerInvariant(), u => u.Id, ct);

        bool IsTrigger(string email) => clients.Resolve(email).IsClient || filters.Any(f => PolicyMatch.SenderMatches(email, f));

        foreach (var threadId in threadIds.Distinct())
        {
            var messages = await source.ReadThreadAsync(session, threadId, ct);
            if (messages.Count == 0)
            {
                continue;
            }

            var state = MailThreads.Evaluate(messages, mailbox, clients.OrgDomains, IsTrigger);

            foreach (var link in tracked.Where(t => t.ThreadId == threadId && t.RepliedAt is null))
            {
                var trigger = await db.TriggerEvents.SingleAsync(e => e.Id == link.TriggerEventId, ct);
                if (state.LastReply is { } reply && reply.At > trigger.OccurredAt)
                {
                    link.RepliedAt = reply.At;
                    link.RepliedByUserId = orgUsers.TryGetValue(reply.From.Email, out var id) ? id : connection.UserId;
                    var task = await db.WorkItems.AsNoTracking().FirstOrDefaultAsync(w => w.TriggerEventId == trigger.Id, ct);
                    foreach (var who in new[] { task?.OwnerId, link.RepliedByUserId }.OfType<Guid>().Distinct())
                    {
                        await people.AlertAsync(who, AlertKind.ReplyDetected, AlertLevel.Digest, task?.Id, trigger.Id, task?.Title ?? trigger.Summary ?? "", ct: ct);
                    }
                }
            }

            await db.SaveChangesAsync(ct);

            if (state.Waiting && state.WaitingSince is { } first && policies.Count > 0)
            {
                var latest = messages.OrderBy(m => m.At).Last();
                var match = clients.Resolve(first.From.Email);
                var company = match.Company ?? CompanyFromDomain(first.From.Domain);
                await triggers.RaiseAsync(new TriggerInput
                {
                    Source = sourceKind,
                    ExternalId = first.MessageIdHeader ?? $"gmail:{connection.Id}:{threadId}:{first.Id}",
                    OccurredAt = first.At,
                    Title = $"Reply to {first.From.FirstName} · {company}",
                    Summary = $"{first.From.Name ?? first.From.Email} ({company}) · {first.Subject}",
                    Url = $"https://mail.google.com/mail/u/{Uri.EscapeDataString(mailbox)}/#all/{threadId}",
                    SenderEmail = first.From.Email,
                    RecipientUserId = shared ? null : connection.UserId,
                    Tag = "client email",
                    Thread = new MailThreadLink(connection.Id, shared ? null : connection.UserId, threadId, first.From.Email, first.From.Name, first.Subject, latest.At),
                }, ct: ct);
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
