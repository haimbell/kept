using Kept.Api.Demo;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Member;

/// <summary>
/// seed-demo, member screens: links Maya's client email and the Lumen Labs signup to their policies, gives the
/// reply the design's tags and estimates, adds the week's kept commitments and CRM upkeep, and a move past the
/// window on Tom's week so Dana's Needs attention has a team item.
/// </summary>
public sealed class MemberDemoSeeder : IDemoSeeder
{
    public int Order => 10;

    public async Task SeedAsync(DemoContext d, CancellationToken ct)
    {
        var db = d.Db;
        var (maya, tom) = (d.People["maya"], d.People["tom"]);

        var policies = await db.ResponsePolicies.ToDictionaryAsync(p => p.Name, ct);
        foreach (var trigger in await db.TriggerEvents.ToListAsync(ct))
        {
            trigger.PolicyId = trigger.Source == TriggerSource.Webhook
                ? policies.GetValueOrDefault("New signup outreach")?.Id
                : policies.GetValueOrDefault(trigger.ClientTier == "Key account" ? "Client email · key accounts" : "Client email · standard")?.Id;
            if (trigger.Source == TriggerSource.Mailbox)
            {
                trigger.Url ??= "https://mail.halden.example/thread/" + trigger.ExternalId;
            }
        }

        // Client meetings link back to the calendar, as synced events do.
        foreach (var meeting in await db.CalendarEvents.Where(e => e.Audience == Core.Calendar.MeetingAudience.Client).ToListAsync(ct))
        {
            meeting.Url ??= $"https://calendar.halden.example/event/{meeting.Id:N}";
        }

        var reply = await db.WorkItems.SingleAsync(i => i.Title == "Reply to Lina · Brightpath", ct);
        reply.Tags = ["key account", "trial", "#onboarding"];
        reply.HintEffortSeconds = 15 * 60;
        reply.MinBlockMinutes = 30;

        db.RecurringWork.Add(new RecurringWork
        {
            OrgId = d.Org.Id, OwnerId = maya.Id, Title = "CRM upkeep", MinMinutes = 60, TargetMinutes = 60, MaxMinutes = 120,
            ContextId = d.Contexts["crm"].Id, Rank = 30, MinBlockMinutes = 30, Horizon = Horizon.WhenThereIsRoom,
        });

        // Earlier this week: work Maya committed to and did on time.
        foreach (var (title, day, due) in new[] { ("Send the Lumen Labs intro deck", 0, "12:00"), ("Northwind pricing follow-up", 0, "16:00"), ("Update the Brightpath account notes", 1, "11:00") })
        {
            var done = new WorkItem
            {
                OrgId = d.Org.Id, OwnerId = maya.Id, CreatedById = maya.Id, Title = title, EffortSeconds = 30 * 60,
                Status = WorkStatus.Done, CompletedAt = d.At(day, due).AddMinutes(-40), ContextId = d.Contexts["email"].Id,
            };
            db.WorkItems.Add(done);
            db.Commitments.Add(new Commitment
            {
                OrgId = d.Org.Id, WorkItemId = done.Id, CommittedById = maya.Id, DueAt = d.At(day, due), EstimateSeconds = 1800,
                State = CommitmentState.Kept, CreatedAt = d.At(day, "09:30"), ClosedAt = done.CompletedAt,
            });
            db.PlanEvents.Add(new PlanEvent { OrgId = d.Org.Id, WorkItemId = done.Id, UserId = maya.Id, ActorId = maya.Id, Kind = PlanEventKind.Completed, At = done.CompletedAt!.Value });
        }

        // Tom moved his demo follow-ups past their window: Dana sees it with the reason.
        var followUp = await db.WorkItems.SingleAsync(i => i.Title == "Follow up on demo requests", ct);
        followUp.DeadlineAt = d.At(2, "17:00");
        followUp.NotBefore = d.At(7, "10:00");
        db.PlanEvents.Add(new PlanEvent
        {
            OrgId = d.Org.Id, WorkItemId = followUp.Id, UserId = tom.Id, ActorId = tom.Id, Kind = PlanEventKind.MovedPastWindow,
            ReasonCode = MoveReasons.WaitingOnSomeone, Reason = "Waiting on the prospects to confirm times", At = d.At(1, "16:20"),
            After = MemberWork.Spans([new Planning.SpanDto(d.At(7, "10:00"), d.At(7, "10:45"))]),
        });
    }
}
