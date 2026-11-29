using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Policies;
using Kept.Api.Sources;

namespace Kept.Api.Sample;

/// <summary>
/// The sample sources behind the real connector interfaces: each one reports what <see cref="SampleDay"/> says has
/// happened by <c>now</c>, and the real syncs (<c>CalendarSync</c>, <c>MailboxSync</c>, <c>CrmSync</c>, <c>SignalSync</c>)
/// take it from there, so items go through intake, the response policies, ranking and notifications like real ones.
/// </summary>
public sealed class SampleCalendar(SamplePerson person, DateTimeOffset now) : ICalendarSource
{
    public const int AheadDays = 14;

    public string Provider => Providers.GoogleCalendar;

    public Task<CalendarPage> ReadCalendarAsync(ConnectorSession session, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, person.Zone).DateTime);
        var items = new List<CalendarItem>();
        for (var day = today.AddDays(-7); day <= today.AddDays(AheadDays); day = day.AddDays(1))
        {
            foreach (var m in SampleDay.For(person, day).Meetings)
            {
                // Booked during the day: not on the calendar until then.
                if ((m.AddedAt is { } added && added > now) || m.End < from || m.Start > to)
                {
                    continue;
                }

                items.Add(new CalendarItem(m.Id, m.Title, m.Start, m.End, AllDay: false, OutOfOffice: false, Free: false, m.Attendees,
                    SampleCast.Link($"calendar/event/{m.Id}")));
            }
        }

        return Task.FromResult(new CalendarPage(items, [], FullWindow: true));
    }
}

/// <summary>The sample mailbox: client threads, read as metadata the way the Gmail connector reads them.</summary>
public sealed class SampleMailbox(SamplePerson person, DateTimeOffset now) : ITriggerSource
{
    public string Provider => Providers.Gmail;

    public Task<IReadOnlyList<MailThreadRef>> FindThreadsAsync(ConnectorSession session, IReadOnlyCollection<string> senders, DateTimeOffset since, CancellationToken ct)
    {
        IReadOnlyList<MailThreadRef> threads = [.. SampleDay.Recent(person, now).SelectMany(d => d.Mail)
            .Where(m => m.At <= now && m.LatestBy(now) >= since && senders.Any(s => PolicyMatch.SenderMatches(m.From.Email, s)))
            .Select(m => new MailThreadRef(m.ThreadId))];
        return Task.FromResult(threads);
    }

    public Task<IReadOnlyList<MailMessage>> ReadThreadAsync(ConnectorSession session, string threadId, CancellationToken ct)
    {
        var mail = SampleDay.FindThread(person, threadId);
        if (mail is null || mail.At > now)
        {
            return Task.FromResult<IReadOnlyList<MailMessage>>([]);
        }

        var from = new MailAddress(mail.From.Email, mail.From.Name);
        var messages = new List<MailMessage> { new($"{threadId}-1", mail.At, from, [person.Email], [], mail.Subject, mail.MessageId, false, mail.Snippet) };
        if (mail.FollowUpAt is { } nudge && nudge <= now)
        {
            messages.Add(new($"{threadId}-2", nudge, from, [person.Email], [], "Re: " + mail.Subject, $"<{threadId}-2@{SampleCast.LinkHost}>", false,
                "Just checking in on this one, any update?"));
        }

        if (mail.RepliedAt is { } reply && reply <= now)
        {
            messages.Add(new($"{threadId}-r", reply, new MailAddress(person.Email, person.FirstName), [mail.From.Email], [], "Re: " + mail.Subject,
                $"<{threadId}-r@{SampleCast.LinkHost}>", false));
        }

        return Task.FromResult<IReadOnlyList<MailMessage>>(messages);
    }

    public string? ThreadUrl(string mailbox, string threadId) => SampleCast.Link($"gmail/thread/{threadId}");
}

/// <summary>
/// The sample CRM: the sample client companies with their tiers and account owners, and their contacts. Owners are
/// the people trying sample data (in turn) and, for two companies, a colleague who is not on Kept.
/// </summary>
public sealed class SampleCrm(IReadOnlyList<string> ownerEmails) : IClientDirectory
{
    public string Provider => Providers.Twenty;

    public Task<ClientDirectory> ReadClientsAsync(ConnectorSession session, CancellationToken ct)
    {
        var owners = ownerEmails.Select((email, i) => new CrmOwner($"owner-{i}", email.ToLowerInvariant())).ToList();
        var colleague = new CrmOwner("owner-colleague", SampleCast.AccountOwnerColleague.Email);
        var clients = new List<CrmClient>();
        var turn = 0;
        foreach (var c in SampleCast.Companies)
        {
            var owner = c.OwnedByColleague || owners.Count == 0 ? colleague.ExternalId : owners[turn++ % owners.Count].ExternalId;
            clients.Add(new CrmClient(CrmRecordKind.Company, c.Id, c.Name, c.Domain, [], null, c.Tier, owner));
            clients.AddRange(c.Contacts.Select(p => new CrmClient(CrmRecordKind.Person, p.Id, p.Name, null, [p.Email], c.Id, null, null)));
        }

        return Task.FromResult(new ClientDirectory(clients, [.. owners, colleague]));
    }
}

/// <summary>Sample Slack or GitHub: the day's signals that have happened by now, resolved once they are done in the source.</summary>
public sealed class SampleSignals(string provider, SamplePerson person) : ISignalConnector
{
    public string Provider => provider;

    public Task<IReadOnlyList<Signal>> PullAsync(SignalPull pull, CancellationToken ct)
    {
        var now = pull.Now;
        IReadOnlyList<Signal> signals = [.. SampleDay.Recent(person, now)
            .SelectMany(d => provider == SignalProviders.GitHub ? d.GitHub : d.Slack)
            .Where(s => s.Signal.OccurredAt <= now)
            .OrderBy(s => s.Signal.OccurredAt)
            .Select(s => s.ResolvedAt is { } done && done <= now
                ? s.Signal with { ResolvedInSource = true, ResolvedAt = done, ResolvedBy = s.ResolvedBy, LastActivityAt = done }
                : s.Signal)];
        pull.Session.Cursor = now.ToString("O");
        return Task.FromResult(signals);
    }
}
