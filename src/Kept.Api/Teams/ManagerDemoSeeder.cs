using System.Text.Json;
using Kept.Api.Demo;
using Kept.Core.Calendar;
using Kept.Core.Integrations;
using Kept.Core.People;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

/// <summary>
/// The Team and Person screens' sample data: three weeks of actuals so load has a history, Tom heavy and over his
/// range for weeks, Sam part-time and under, Noa light but inside her new-joiner range, Maya in range; moves past
/// the window with reasons, kept commitments, client email response times and who connected a mailbox.
/// </summary>
public sealed class ManagerDemoSeeder(TimeProvider clock) : IDemoSeeder
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public int Order => 10;

    public async Task SeedAsync(DemoContext d, CancellationToken ct)
    {
        var db = d.Db;
        var (maya, tom, noa, sam, dana) = (d.People["maya"], d.People["tom"], d.People["noa"], d.People["sam"], d.People["dana"]);
        var now = clock.GetUtcNow();

        // Sam works Monday to Wednesday.
        var samHours = await db.WorkingHours.SingleAsync(h => h.UserId == sam.Id, ct);
        samHours.Periods = [.. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday }
            .Select(day => new WorkingPeriod { Day = day, Start = new TimeOnly(9, 0), End = new TimeOnly(17, 30) })];
        var samDaysOff = await db.CalendarEvents.Where(e => e.UserId == sam.Id).ToListAsync(ct);
        db.CalendarEvents.RemoveRange(samDaysOff.Where(e => TimeZoneInfo.ConvertTime(e.Start, d.Zone).DayOfWeek is DayOfWeek.Thursday or DayOfWeek.Friday));

        // Tom's week is full of client calls and proposals.
        for (var day = 0; day < 5; day++)
        {
            db.CalendarEvents.Add(new CalendarEvent
            {
                OrgId = d.Org.Id, UserId = tom.Id, Title = $"Client call · {new[] { "Ostra Foods", "Vela Studio", "Northwind", "Ostra Foods", "Brightpath" }[day]}",
                Start = d.At(day, "13:00"), End = d.At(day, "15:00"), Kind = CalendarEventKind.Meeting, Audience = MeetingAudience.Client, Lateness = Lateness.BeOnTime,
            });
        }

        WorkItem Task(KeptUser owner, KeptUser by, string title, int minutes, Action<WorkItem>? more = null)
        {
            var item = new WorkItem { OrgId = d.Org.Id, OwnerId = owner.Id, CreatedById = by.Id, Title = title, EffortSeconds = minutes * 60, Splittable = minutes > 90, MinBlockMinutes = minutes > 90 ? 45 : 15 };
            more?.Invoke(item);
            db.WorkItems.Add(item);
            db.PlanEvents.Add(new PlanEvent { OrgId = d.Org.Id, WorkItemId = item.Id, ActorId = by.Id, Kind = PlanEventKind.Created, At = item.CreatedAt });
            return item;
        }

        void Moved(WorkItem task, KeptUser owner, DateTimeOffset from, DateTimeOffset to, string reason, DateTimeOffset at) => db.PlanEvents.Add(new PlanEvent
        {
            OrgId = d.Org.Id,
            WorkItemId = task.Id,
            UserId = owner.Id,
            ActorId = owner.Id,
            Kind = PlanEventKind.MovedPastWindow,
            Reason = reason,
            Before = JsonSerializer.Serialize(new[] { new { start = from, end = from.AddMinutes(30) } }, Json),
            After = JsonSerializer.Serialize(new[] { new { start = to, end = to.AddMinutes(30) } }, Json),
            At = at,
        });

        Task(tom, dana, "QBR deck · Northwind", 480, t => { t.Rank = 75; t.ContextId = d.Contexts["docs"].Id; t.Tags = ["key account"]; });
        Task(tom, tom, "Ostra renewal terms", 240, t => { t.Rank = 70; t.ContextId = d.Contexts["docs"].Id; t.Tags = ["renewal"]; });
        Task(tom, tom, "Pricing questions · Vela", 120, t => { t.Rank = 60; t.ContextId = d.Contexts["email"].Id; });
        Task(noa, dana, "Product training modules", 300, t => { t.Rank = 55; t.Tags = ["onboarding"]; });
        Task(noa, noa, "Draft first outreach emails", 90, t => { t.Rank = 50; t.ContextId = d.Contexts["email"].Id; });

        // Moves past the window this week, each with the reason given.
        var ostra = Task(tom, tom, "Reply · Ostra Foods", 30, t => { t.TimeClass = TimeClass.DeadlineBound; t.DeadlineAt = d.At(3, "10:00"); t.ContextId = d.Contexts["email"].Id; });
        var vela = Task(tom, dana, "Quote · Vela Studio", 45, t => { t.TimeClass = TimeClass.DeadlineBound; t.DeadlineAt = d.At(4, "09:30"); t.ContextId = d.Contexts["email"].Id; });
        var mayaMove = Task(maya, maya, "Proposal · Lumen Labs", 60, t => { t.TimeClass = TimeClass.DeadlineBound; t.DeadlineAt = d.At(3, "17:00"); });
        Moved(ostra, tom, d.At(1, "15:00"), d.At(3, "10:00"), "Out of office", d.At(1, "11:00"));
        Moved(vela, tom, d.At(2, "12:00"), d.At(4, "09:30"), "Agreed with manager", d.At(2, "09:40"));
        Moved(mayaMove, maya, d.At(2, "11:00"), d.At(3, "16:00"), "Waiting on the client's numbers", d.At(1, "16:20"));
        foreach (var (task, owner, due) in new[] { (ostra, tom, d.At(1, "15:00")), (vela, tom, d.At(2, "12:00")) })
        {
            db.Commitments.Add(new Commitment { OrgId = d.Org.Id, WorkItemId = task.Id, CommittedById = owner.Id, DueAt = due, EstimateSeconds = task.EffortSeconds!.Value, State = CommitmentState.Renegotiated, ClosedAt = due.AddHours(-2) });
        }

        // Three weeks of actuals, then the days of this week already gone. Minutes per working day, per week back.
        var profile = new Dictionary<KeptUser, int[]>
        {
            [tom] = [460, 480, 470],
            [maya] = [280, 270, 275],
            [noa] = [120, 130, 130],
            [sam] = [320, 220, 210],
        };
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, d.Zone).DateTime);
        var kept = 0;
        foreach (var (person, minutes) in profile)
        {
            var hours = person == sam ? samHours.Periods : (await db.WorkingHours.SingleAsync(h => h.UserId == person.Id, ct)).Periods;
            for (var offset = -21; offset < 7; offset++)
            {
                var date = d.WeekStart.AddDays(offset);
                if (date >= today || hours.All(p => p.Day != date.DayOfWeek))
                {
                    continue;
                }

                var weekBack = offset < 0 ? (offset + 21) / 7 : 2;
                var total = minutes[weekBack] + ((date.DayNumber % 3) - 1) * 10;
                var thisWeek = offset >= 0;
                var cursor = d.At(offset, thisWeek ? "09:30" : "09:00");
                if (thisWeek)
                {
                    total -= 30; // the standup is already on the calendar
                }

                // Tom's past weeks carry his kept commitments: an hour's estimate that took 1.3×.
                if (person == tom && !thisWeek && kept < 11 && offset >= -19)
                {
                    kept++;
                    var done = Task(tom, kept % 3 == 0 ? dana : tom, $"Follow-up · {new[] { "Ostra Foods", "Vela Studio", "Northwind", "Brightpath" }[kept % 4]} #{kept}", 60, t =>
                    {
                        t.Status = WorkStatus.Done;
                        t.CompletedAt = cursor.AddMinutes(78);
                        t.Splittable = false;
                    });
                    db.TimeEntries.Add(new TimeEntry { OrgId = d.Org.Id, UserId = tom.Id, WorkItemId = done.Id, Start = cursor, End = cursor.AddMinutes(78), Source = TimeEntrySource.Prompt });
                    db.Commitments.Add(new Commitment { OrgId = d.Org.Id, WorkItemId = done.Id, CommittedById = tom.Id, DueAt = cursor.AddHours(3), EstimateSeconds = 3600, State = CommitmentState.Kept, ClosedAt = cursor.AddMinutes(78) });
                    cursor = cursor.AddMinutes(78);
                    total -= 78;
                }

                db.TimeEntries.Add(new TimeEntry { OrgId = d.Org.Id, UserId = person.Id, Start = cursor, End = cursor.AddMinutes(Math.Max(0, total)), Source = TimeEntrySource.Timer });
            }
        }

        // Client emails answered this week: all on time for key accounts, one standard reply late.
        var replies = new[]
        {
            (tom, "Key account", 1, 40), (tom, "Key account", 2, 55), (tom, "Standard", 2, 300), (tom, "Standard", 3, 1600),
            (maya, "Key account", 0, 30), (maya, "Standard", 1, 200), (maya, "Standard", 2, 180),
        };
        var n = 0;
        foreach (var (owner, tier, day, responseMinutes) in replies)
        {
            var occurred = d.At(day, "10:00");
            var trigger = new TriggerEvent
            {
                OrgId = d.Org.Id, Source = TriggerSource.Mailbox, ExternalId = $"demo-thread-manager-{++n}", OccurredAt = occurred,
                Summary = $"Client email #{n}", ClientTier = tier, ResolvedAt = occurred.AddMinutes(responseMinutes), ResponseSeconds = responseMinutes * 60,
            };
            db.TriggerEvents.Add(trigger);
            Task(owner, owner, $"Reply · client email #{n}", 20, t =>
            {
                t.TimeClass = TimeClass.DeadlineBound;
                t.TriggerEventId = trigger.Id;
                t.DeadlineAt = occurred.AddMinutes(tier == "Key account" ? 240 : 1440);
                t.Status = WorkStatus.Done;
                t.CompletedAt = trigger.ResolvedAt;
            });
        }

        // Who connected their own mailbox and calendar (only if the connectors' seed didn't already).
        foreach (var person in new[] { maya, tom, noa })
        {
            if (!await db.Connections.AnyAsync(c => c.UserId == person.Id, ct))
            {
                db.Connections.AddRange(
                    new Connection { OrgId = d.Org.Id, Provider = "gmail", Scope = ConnectionScope.User, UserId = person.Id, ConnectedById = person.Id, DisplayName = person.Email!, LastSyncedAt = now },
                    new Connection { OrgId = d.Org.Id, Provider = "google-calendar", Scope = ConnectionScope.User, UserId = person.Id, ConnectedById = person.Id, DisplayName = person.Email!, LastSyncedAt = now });
            }
        }
    }
}
