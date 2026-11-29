using Kept.Api.Demo;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Intake;

/// <summary>
/// seed-demo, intake part: what Maya's Gmail and Google Calendar sent in today and what intake did with each, so the
/// Incoming feed and the Sources strip have something to show. Received "today" by the real clock (the feed's window),
/// linked to the demo's own tasks.
/// </summary>
public sealed class IntakeDemoSeeder(TimeProvider clock) : IDemoSeeder
{
    public int Order => 20;

    public async Task SeedAsync(DemoContext demo, CancellationToken ct)
    {
        var db = demo.Db;
        var maya = demo.People["maya"];
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, demo.Zone).DateTime);
        var startOfDay = PlanningCalendar.At(today, TimeOnly.MinValue, demo.Zone);
        // Minutes ago, but never before the start of today: the feed shows today's arrivals.
        DateTimeOffset Ago(int minutes) => now.AddMinutes(-minutes) is var at && at > startOfDay ? at : startOfDay.AddMinutes(1);

        // Maya's own connections, synced a few minutes ago (another seeder may have added them already).
        var mine = await db.Connections.Where(c => c.UserId == maya.Id).ToListAsync(ct);
        foreach (var provider in new[] { SignalProviders.Gmail, SignalProviders.GoogleCalendar })
        {
            var connection = mine.FirstOrDefault(c => c.Provider == provider);
            if (connection is null)
            {
                connection = new Connection
                {
                    OrgId = demo.Org.Id, Provider = provider, Scope = ConnectionScope.User, UserId = maya.Id, ConnectedById = maya.Id,
                    DisplayName = maya.Email!, ConnectedAt = now.AddDays(-14),
                };
                db.Connections.Add(connection);
                mine.Add(connection);
            }

            connection.LastSyncedAt = Ago(4);
        }

        Guid ConnectionOf(string provider) => mine.First(c => c.Provider == provider).Id;
        var reply = await db.WorkItems.SingleAsync(i => i.Title == "Reply to Lina · Brightpath", ct);
        var report = await db.WorkItems.SingleAsync(i => i.Title == "Q1 partner report draft", ct);

        IncomingSignal Gmail(string id, string title, string from, string email, int minutesAgo, string? snippet = null) => new()
        {
            OrgId = demo.Org.Id,
            UserId = maya.Id,
            Provider = SignalProviders.Gmail,
            ConnectionId = ConnectionOf(SignalProviders.Gmail),
            Kind = SignalKind.MessageAwaitingReply,
            ExternalId = id,
            ThreadId = id,
            Url = $"https://mail.google.com/mail/u/0/#inbox/{id}",
            Title = title,
            ActorName = from,
            ActorKey = email,
            Snippet = snippet ?? $"{from} · {title}",
            OccurredAt = Ago(minutesAgo + 1),
            ReceivedAt = Ago(minutesAgo),
            DecidedAt = Ago(minutesAgo),
        };

        void Source(WorkItem work, IncomingSignal s) =>
            db.WorkItemSources.Add(new WorkItemSource { OrgId = demo.Org.Id, WorkItemId = work.Id, SignalId = s.Id, Provider = s.Provider, ExternalId = s.ExternalId, ThreadId = s.ThreadId, Url = s.Url, Title = s.Title });

        // 1. Lina's question: the key-account policy owns it, and it was already on Maya's plan.
        var lina = Gmail("demo-brightpath-pricing", "Question about the new pricing tiers", "Lina Park", "lina.park@brightpath.example", 95,
            "Hi Maya, we saw the new pricing page. Does the Growth tier still include SSO, or would we need Enterprise for that? We're 42 seats today and planning for 60 by summer.");
        lina.ActionTitle = "Reply to Lina · Brightpath";
        lina.Outcome = IntakeOutcome.Linked;
        lina.DecidedBy = IntakeDecider.Policy;
        lina.Reason = "Client email · key accounts: reply within 1 working hour, by 14:00 at the latest";
        lina.Rule = "policy";
        lina.WorkItemId = reply.Id;
        lina.Urgency = SignalUrgency.High;
        Source(reply, lina);

        // 2. Adèle asks for the seat count: new work, sized by the intake agent.
        var adele = Gmail("demo-brightpath-seats", "Seat count before the renewal", "Adèle Martin", "adele.martin@brightpath.example", 50,
            "Before we sign the renewal, can you confirm the final seat count on our side? Finance needs it by Friday to raise the PO.");
        adele.ActionTitle = "Confirm the seat count with Adèle · Brightpath";
        adele.DueAt = demo.At(4, "16:00");
        var seats = new WorkItem
        {
            OrgId = demo.Org.Id,
            OwnerId = maya.Id,
            CreatedById = maya.Id,
            Title = "Confirm the seat count with Adèle · Brightpath",
            TimeClass = TimeClass.DeadlineBound,
            HintEffortSeconds = 15 * 60,
            MinBlockMinutes = 15,
            DeadlineAt = adele.DueAt,
            Horizon = Horizon.ThisWeek,
            Rank = 60,
            ContextId = demo.Contexts["email"].Id,
            Tags = ["client email"],
        };
        db.WorkItems.Add(seats);
        adele.Outcome = IntakeOutcome.Created;
        adele.DecidedBy = IntakeDecider.Ai;
        adele.Reason = "Adèle needs the final seat count before Friday; a short reply from you; about 15 min";
        adele.WorkItemId = seats.Id;
        adele.EffortMinutes = 15;
        adele.MinBlockMinutes = 15;
        adele.Context = "Email";
        adele.Model = "demo";
        Source(seats, adele);
        db.PlanEvents.Add(new PlanEvent { OrgId = demo.Org.Id, WorkItemId = seats.Id, UserId = maya.Id, Kind = PlanEventKind.Created, Reason = "Intake: " + adele.Reason, At = adele.ReceivedAt });

        // 3. Oren's numbers belong to the report she already has: linked, no second task.
        var oren = Gmail("demo-partner-numbers", "Partner numbers for the Q1 report", "Oren Bar", "oren@halden.example", 30,
            "Attached the partner numbers for Q1: new logos, churn and the referral split. The EMEA line is still an estimate until Tuesday.");
        oren.Kind = SignalKind.ActionItem;
        oren.Outcome = IntakeOutcome.Linked;
        oren.DecidedBy = IntakeDecider.Ai;
        oren.Reason = "Same work as your task \"Q1 partner report draft\": Oren sent the numbers for it";
        oren.WorkItemId = report.Id;
        oren.Model = "demo";
        Source(report, oren);

        // 4. A newsletter: noise, ignored by rule.
        var digest = Gmail("demo-saas-digest", "Your weekly SaaS pricing digest", "SaaS Weekly", "no-reply@saasweekly.example", 70);
        digest.Kind = SignalKind.Other;
        digest.Outcome = IntakeOutcome.Ignored;
        digest.DecidedBy = IntakeDecider.Rule;
        digest.Reason = "Automated sender (no-reply): nothing for you to do";
        digest.Rule = "noise:no-reply";
        digest.ActorBot = true;

        // 5. Thursday's client call from the calendar: busy time, not a task.
        var call = new IncomingSignal
        {
            OrgId = demo.Org.Id,
            UserId = maya.Id,
            Provider = SignalProviders.GoogleCalendar,
            ConnectionId = ConnectionOf(SignalProviders.GoogleCalendar),
            Kind = SignalKind.Meeting,
            ExternalId = "demo-halden-client-call",
            Url = "https://calendar.google.com/calendar/r",
            Title = "Client call · Halden & Co",
            ActorName = "Dana Levi",
            OccurredAt = demo.At(3, "13:00"),
            ReceivedAt = Ago(120),
            DecidedAt = Ago(120),
            Outcome = IntakeOutcome.Calendar,
            DecidedBy = IntakeDecider.Rule,
            Reason = "Meeting with others: planned as busy time, with prep before it",
            Rule = "meeting",
        };

        db.IncomingSignals.AddRange(lina, adele, oren, digest, call);
        await db.SaveChangesAsync(ct);
    }
}
