using System.Globalization;
using Kept.Core.Intake;
using Kept.Core.People;
using Kept.Core.Scheduling;

namespace Kept.Api.Sample;

/// <summary>Whose sample day it is: their address, first name, time zone and working week.</summary>
/// <param name="Since">The first day sample mail, Slack and GitHub cover: the working day they turned it on. Days before it
/// would only bring work that is already overdue.</param>
public sealed record SamplePerson(Guid UserId, string Email, string FirstName, TimeZoneInfo Zone, IReadOnlyCollection<WorkingPeriod> Periods, DateOnly? Since = null)
{
    /// <summary>Eight hex characters of the user id: keeps every sample id unique per person in the org.</summary>
    public string Tag => UserId.ToString("N")[..8];

    public string Handle => FirstName.ToLowerInvariant().Replace(' ', '.');
}

/// <summary>A client thread in the sample mailbox: the first message, maybe a nudge, maybe the person's reply.</summary>
public sealed record SampleMail(
    string ThreadId,
    string MessageId,
    SampleCompany Company,
    SampleContact From,
    string Subject,
    string Snippet,
    DateTimeOffset At,
    DateTimeOffset? FollowUpAt,
    DateTimeOffset? RepliedAt)
{
    /// <summary>When the thread last changed by <paramref name="now"/>.</summary>
    public DateTimeOffset LatestBy(DateTimeOffset now) => new[] { At, FollowUpAt, RepliedAt }.OfType<DateTimeOffset>().Where(t => t <= now).Max();
}

/// <summary>A meeting on the sample calendar. <see cref="AddedAt"/>: someone booked it during the day; not on the calendar before.</summary>
public sealed record SampleMeeting(string Id, string Title, DateTimeOffset Start, DateTimeOffset End, IReadOnlyList<string> Attendees, DateTimeOffset? AddedAt);

/// <summary>A Slack or GitHub signal as it first appears, and when (if ever) it is done in the source.</summary>
public sealed record SampleSignal(Signal Signal, DateTimeOffset? ResolvedAt, SignalActor? ResolvedBy = null);

/// <summary>One working day of sample content for one person.</summary>
public sealed record SampleDayContent(DateOnly Day, IReadOnlyList<SampleMail> Mail, IReadOnlyList<SampleMeeting> Meetings, IReadOnlyList<SampleSignal> Slack,
    IReadOnlyList<SampleSignal> GitHub)
{
    public static SampleDayContent Empty(DateOnly day) => new(day, [], [], [], []);
}

/// <summary>
/// The sample generator: realistic, varied work for one person and one working day, timed to their own working hours in
/// their own time zone. Deterministic: the same person and day always give the same items, so every sync agrees with
/// the last one and a test can predict it. A morning batch is waiting when the day starts (overnight mail, early Slack),
/// the rest arrives through the day, and some of it resolves by itself (a reply sent, a pull request merged).
/// The connectors only report what has happened by "now".
/// </summary>
public static class SampleDay
{
    /// <summary>Syncs look back this many working days (today included), so what resolves after a day's last sync still resolves.</summary>
    public const int SignalDays = 2;

    private static readonly DateOnly Epoch = new(2026, 1, 1);

    /// <summary>Today (in the person's zone) and the working days before it, newest first, from <see cref="SamplePerson.Since"/> on.</summary>
    public static IReadOnlyList<SampleDayContent> Recent(SamplePerson person, DateTimeOffset now, int days = SignalDays)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, person.Zone).DateTime);
        var list = new List<SampleDayContent>();
        for (var d = today; list.Count < days && d > today.AddDays(-14) && (person.Since is not { } since || d >= since); d = d.AddDays(-1))
        {
            if (Window(person, d) is not null)
            {
                list.Add(For(person, d));
            }
        }

        return list;
    }

    /// <summary>The working day <paramref name="at"/> falls on, or the last one before it (a weekend gives the last working day).</summary>
    public static DateOnly LatestWorkingDay(SamplePerson person, DateTimeOffset at)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, person.Zone).DateTime);
        for (var d = day; d > day.AddDays(-14); d = d.AddDays(-1))
        {
            if (Window(person, d) is not null)
            {
                return d;
            }
        }

        return day;
    }

    /// <summary>The person's working window on a day (first start to last end), or null on a day off.</summary>
    public static (DateTimeOffset Start, DateTimeOffset End)? Window(SamplePerson person, DateOnly day)
    {
        var periods = person.Periods.Where(p => p.Day == day.DayOfWeek && p.End > p.Start).ToList();
        if (periods.Count == 0)
        {
            return null;
        }

        // In UTC: the times go straight into the database.
        return (PlanningCalendar.At(day, periods.Min(p => p.Start), person.Zone).ToUniversalTime(),
            PlanningCalendar.At(day, periods.Max(p => p.End), person.Zone).ToUniversalTime());
    }

    public static SampleDayContent For(SamplePerson person, DateOnly day)
    {
        if (Window(person, day) is not { } window)
        {
            return SampleDayContent.Empty(day);
        }

        var rng = new Random(Seed(person.UserId, day));
        var span = (int)(window.End - window.Start).TotalMinutes;
        var key = $"{person.Tag}-{day:yyyyMMdd}";
        return new SampleDayContent(day, Mail(person, day, window.Start, span, key, rng), Meetings(person, day, window.Start, span, key, rng),
            Slack(person, day, window.Start, span, key, rng), GitHub(person, day, window.Start, span, key, rng));
    }

    /// <summary>Finds a mail thread by its id (it carries its day).</summary>
    public static SampleMail? FindThread(SamplePerson person, string threadId)
    {
        var parts = threadId.Split('-');
        if (parts.Length != 4 || parts[0] != "smp" || parts[1] != person.Tag
            || !DateOnly.TryParseExact(parts[2], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return null;
        }

        return For(person, day).Mail.FirstOrDefault(m => m.ThreadId == threadId);
    }

    // ---------- Mail ----------

    private static List<SampleMail> Mail(SamplePerson person, DateOnly day, DateTimeOffset start, int span, string key, Random rng)
    {
        var count = 5 + rng.Next(3);
        var templates = Shuffle(Enumerable.Range(0, SampleCast.ClientThreads.Length).ToList(), rng);
        var keyClients = SampleCast.Companies.Where(c => c.Tier == "Key").ToList();
        var list = new List<SampleMail>();
        for (var i = 0; i < count; i++)
        {
            // Every day starts with a key client waiting; the rest are anyone.
            var company = i == 0 ? keyClients[DayNumber(day) % keyClients.Count] : SampleCast.Companies[rng.Next(SampleCast.Companies.Length)];
            var contact = company.Contacts[rng.Next(company.Contacts.Count)];
            var (subject, snippet, _) = SampleCast.ClientThreads[templates[i % templates.Count]];
            // The morning batch came in overnight or early; the others through the day.
            var at = i < 3 ? start.AddMinutes(-(20 + rng.Next(600))) : start.AddMinutes(45 + rng.Next(Math.Max(1, span - 90)));
            DateTimeOffset? followUp = i == 2 && count >= 6 ? at.AddMinutes(120 + rng.Next(120)) : null;
            // Some get answered without Kept: the person replied from their phone, a colleague covered.
            DateTimeOffset? replied = i > 0 && followUp is null && rng.NextDouble() < 0.35 ? Max(at, start).AddMinutes(40 + rng.Next(140)) : null;
            var thread = $"smp-{person.Tag}-{day:yyyyMMdd}-{i}";
            list.Add(new SampleMail(thread, $"<{thread}@{SampleCast.LinkHost}>", company, contact, subject, snippet, at, followUp, replied));
        }

        return list;
    }

    // ---------- Calendar ----------

    private static List<SampleMeeting> Meetings(SamplePerson person, DateOnly day, DateTimeOffset start, int span, string key, Random rng)
    {
        var list = new List<SampleMeeting>();
        var taken = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        string[] Team(int n) => [.. Shuffle(SampleCast.Colleagues.ToList(), rng).Take(n).Select(c => c.Email)];

        bool TryPlace(string id, string title, int minutes, string[] attendees, int fromMinute, int toMinute, DateTimeOffset? addedAt = null)
        {
            // On the half hour, like people book.
            fromMinute = (fromMinute + 29) / 30 * 30;
            for (var attempt = 0; attempt < 12; attempt++)
            {
                var slots = Math.Max(1, (toMinute - fromMinute - minutes) / 30);
                var s = start.AddMinutes(fromMinute + rng.Next(slots) * 30);
                var e = s.AddMinutes(minutes);
                if (taken.Any(t => t.Start < e && s < t.End))
                {
                    continue;
                }

                taken.Add((s, e));
                list.Add(new SampleMeeting($"{key}-{id}", title, s, e, attendees, addedAt));
                return true;
            }

            return false;
        }

        // The daily stand-up, first thing.
        var standup = start.AddMinutes(30);
        taken.Add((standup, standup.AddMinutes(15)));
        list.Add(new SampleMeeting($"{key}-standup", "Team stand-up", standup, standup.AddMinutes(15), Team(4), null));

        if (rng.NextDouble() < 0.7)
        {
            var company = SampleCast.Companies[rng.Next(5)];
            var (title, minutes) = SampleCast.ClientMeetings[rng.Next(SampleCast.ClientMeetings.Length)];
            var contact = company.Contacts[0];
            TryPlace("client", title.Replace("{client}", company.Name), minutes, [contact.Email, .. Team(1)], 90, span - 60);
        }

        var internals = 1 + rng.Next(2);
        var picks = Shuffle(SampleCast.InternalMeetings.ToList(), rng);
        for (var i = 0; i < internals; i++)
        {
            TryPlace($"internal{i}", picks[i].Title, picks[i].Minutes, Team(2 + rng.Next(3)), 60, span - 30);
        }

        // Half the days, someone books a short sync during the day: it shows up on a later sync.
        if (rng.NextDouble() < 0.5)
        {
            var company = SampleCast.Companies[rng.Next(SampleCast.Companies.Length)];
            TryPlace("added", $"Quick sync: {company.Name} escalation", 30, Team(2), (int)(span * 0.6), span - 15, start.AddMinutes(span * 0.35));
        }

        return [.. list.OrderBy(m => m.Start)];
    }

    // ---------- Slack ----------

    private static List<SampleSignal> Slack(SamplePerson person, DateOnly day, DateTimeOffset start, int span, string key, Random rng)
    {
        var count = 4 + rng.Next(3);
        var templates = Shuffle(Enumerable.Range(0, SampleCast.SlackMessages.Length).ToList(), rng);
        var list = new List<SampleSignal>();
        for (var i = 0; i < count; i++)
        {
            var who = SampleCast.Colleagues[rng.Next(SampleCast.Colleagues.Length)];
            var (template, mention) = SampleCast.SlackMessages[templates[i % templates.Count]];
            var client = SampleCast.Companies[rng.Next(SampleCast.Companies.Length)].Name;
            var text = template.Replace("{client}", client).Replace("@you", "@" + person.Handle);
            var at = i < 2 ? start.AddMinutes(-(10 + rng.Next(110))) : start.AddMinutes(20 + rng.Next(Math.Max(1, span - 40)));
            var channel = mention ? SampleCast.Channels[rng.Next(SampleCast.Channels.Length)] : "Direct message";
            var id = $"smp:{key}:slack{i}";
            var url = SampleCast.Link($"slack/archives/{(mention ? channel.TrimStart('#') : "dm-" + who.Handle)}/p{at.ToUnixTimeMilliseconds()}");
            var signal = new Signal
            {
                Provider = SignalProviders.Slack,
                Kind = mention ? SignalKind.Mention : SignalKind.MessageAwaitingReply,
                ExternalId = id,
                ThreadId = id,
                Url = url,
                Title = mention ? $"Mention by {who.Name} in {channel}" : $"Direct message from {who.Name}",
                ActionTitle = mention ? $"Reply to {who.Name} in {channel}" : $"Reply to {who.Name}",
                Snippet = text,
                Actor = new SignalActor(who.Name, Handle: "@" + who.Handle),
                Channel = channel,
                OccurredAt = at,
                LastActivityAt = at,
            };
            DateTimeOffset? resolved = rng.NextDouble() < 0.3 ? Max(at, start).AddMinutes(20 + rng.Next(100)) : null;
            list.Add(new SampleSignal(signal, resolved));
        }

        // A bot in #eng: intake sees it and leaves it out of the plan.
        var deployAt = start.AddMinutes(span * 0.5);
        list.Add(new SampleSignal(new Signal
        {
            Provider = SignalProviders.Slack,
            Kind = SignalKind.Mention,
            ExternalId = $"smp:{key}:deploybot",
            ThreadId = $"smp:{key}:deploybot",
            Url = SampleCast.Link($"slack/archives/eng/p{deployAt.ToUnixTimeMilliseconds()}"),
            Title = "Mention by Deploy Bot in #eng",
            Snippet = $"@{person.Handle} deploy of api v2.{DayNumber(day) % 50}.0 finished: all checks green",
            Actor = new SignalActor("Deploy Bot", Handle: "@deploybot", Bot: true),
            Channel = "#eng",
            OccurredAt = deployAt,
            LastActivityAt = deployAt,
        }, null));
        return list;
    }

    // ---------- GitHub ----------

    private static List<SampleSignal> GitHub(SamplePerson person, DateOnly day, DateTimeOffset start, int span, string key, Random rng)
    {
        var list = new List<SampleSignal>();
        var number = 1000 + DayNumber(day) * 4;
        DateTimeOffset When(bool morning) => morning ? start.AddMinutes(-(30 + rng.Next(300))) : start.AddMinutes(30 + rng.Next(Math.Max(1, span - 60)));
        SignalActor Actor(SampleColleague c) => new(c.Name, Handle: c.Handle);

        // A review request every morning (opened overnight); half are merged by someone else later in the day.
        {
            var who = SampleCast.Colleagues[rng.Next(SampleCast.Colleagues.Length)];
            var repo = SampleCast.Repos[rng.Next(SampleCast.Repos.Length)];
            var title = SampleCast.PullRequests[rng.Next(SampleCast.PullRequests.Length)];
            var thread = $"{repo}#{number}";
            var at = When(true);
            var signal = new Signal
            {
                Provider = SignalProviders.GitHub,
                Kind = SignalKind.ReviewRequest,
                ExternalId = $"review:{thread}",
                ThreadId = thread,
                Url = SampleCast.Link($"github/{repo}/pull/{number}"),
                Title = title,
                ActionTitle = $"Review PR #{number} · {title}",
                Snippet = $"{who.Name} asked for your review on {thread}",
                Actor = Actor(who),
                Channel = repo,
                OccurredAt = at,
                LastActivityAt = at,
            };
            var merged = rng.NextDouble() < 0.5 ? Max(at, start).AddMinutes(120 + rng.Next(180)) : (DateTimeOffset?)null;
            list.Add(new SampleSignal(signal, merged, merged is null ? null : Actor(who)));
        }

        if (rng.NextDouble() < 0.65)
        {
            var who = SampleCast.Colleagues[rng.Next(SampleCast.Colleagues.Length)];
            var repo = SampleCast.Repos[rng.Next(SampleCast.Repos.Length)];
            var title = SampleCast.Issues[rng.Next(SampleCast.Issues.Length)];
            var thread = $"{repo}#{number + 1}";
            var at = When(rng.NextDouble() < 0.6);
            // Some issues come with a due date two working days out.
            DateTimeOffset? due = rng.NextDouble() < 0.4 ? start.AddDays(2).AddMinutes(span) : null;
            list.Add(new SampleSignal(new Signal
            {
                Provider = SignalProviders.GitHub,
                Kind = SignalKind.AssignedIssue,
                ExternalId = $"assigned:{thread}",
                ThreadId = thread,
                Url = SampleCast.Link($"github/{repo}/issues/{number + 1}"),
                Title = title,
                ActionTitle = $"{title} · {thread}",
                Snippet = $"{who.Name} assigned you issue {thread}",
                Actor = Actor(who),
                Channel = repo,
                OccurredAt = at,
                LastActivityAt = at,
                DueAt = due,
                Urgency = title.StartsWith("Export fails", StringComparison.Ordinal) ? SignalUrgency.High : SignalUrgency.Normal,
            }, null));
        }

        if (rng.NextDouble() < 0.45)
        {
            var who = SampleCast.Colleagues[rng.Next(SampleCast.Colleagues.Length)];
            var repo = SampleCast.Repos[rng.Next(SampleCast.Repos.Length)];
            var title = SampleCast.PullRequests[rng.Next(SampleCast.PullRequests.Length)];
            var thread = $"{repo}#{number + 2}";
            var at = When(false);
            var signal = new Signal
            {
                Provider = SignalProviders.GitHub,
                Kind = SignalKind.Mention,
                ExternalId = $"mention:{thread}:c{number}",
                ThreadId = thread,
                Url = SampleCast.Link($"github/{repo}/pull/{number + 2}"),
                Title = title,
                ActionTitle = $"Reply to {who.Name} · {title}",
                Snippet = $"{who.Name} mentioned you: @{person.Handle} does this match what the client asked for?",
                Actor = Actor(who),
                Channel = repo,
                OccurredAt = at,
                LastActivityAt = at,
            };
            DateTimeOffset? answered = rng.NextDouble() < 0.4 ? at.AddMinutes(60 + rng.Next(120)) : null;
            list.Add(new SampleSignal(signal, answered));
        }

        return list;
    }

    // ---------- Helpers ----------

    public static int DayNumber(DateOnly day) => Math.Max(0, day.DayNumber - Epoch.DayNumber);

    /// <summary>A stable seed (string.GetHashCode is randomised per process): FNV-1a over the person and the day.</summary>
    private static int Seed(Guid userId, DateOnly day)
    {
        unchecked
        {
            var hash = 2166136261u;
            foreach (var b in userId.ToByteArray().Concat(BitConverter.GetBytes(day.DayNumber)))
            {
                hash = (hash ^ b) * 16777619u;
            }

            return (int)(hash & 0x7fffffff);
        }
    }

    private static List<T> Shuffle<T>(List<T> items, Random rng)
    {
        for (var i = items.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }

        return items;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}
