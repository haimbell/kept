using Kept.Api.Attention;
using Kept.Api.Member;
using Kept.Api.Notifications;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Core.Notifications;
using Kept.Core.Planning;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Acceptance;

/// <summary>
/// A task someone else gave a person waits for their reply, and any reply clears it: Accept (at the time Kept proposed),
/// Pick a time (their own), or Can't by then (a reason, which their manager sees; the task goes back to whoever gave it).
/// Seen is only logged, as a signal for the manager. Every way of replying runs these (Needs attention, the push's
/// Accept button, MCP), so the commitment, plan events and replan are the same everywhere.
/// </summary>
public sealed class AcceptanceService(KeptDbContext db, PlanningService planning, TimeProvider clock)
{
    /// <summary>The push's Accept button works this long after the push went out.</summary>
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(12);

    /// <summary>
    /// Accepts a task of the person's: a commitment due then, with their estimate if they gave one. Its tentative time
    /// becomes firm. With <paramref name="start"/> (Pick a time) the task moves there instead: placed by hand from then
    /// for its estimate, due when that ends, which must be before the task is needed (else it is "can't by then").
    /// </summary>
    public async Task<TaskActionResult<CommitmentRefDto>> CommitAsync(Actor me, Guid id, DateTimeOffset dueAt, int? estimateSeconds, AcceptanceReply reply, CancellationToken ct,
        DateTimeOffset? start = null)
    {
        var now = clock.GetUtcNow();
        if (estimateSeconds is <= 0 or > WorkItem.MaxEffortSeconds)
        {
            return new(TaskActionStatus.Invalid, Errors: new() { ["estimateSeconds"] = ["Give an estimate up to 7 days."] });
        }

        var item = await db.WorkItems.SingleOrDefaultAsync(i => i.Id == id && i.OwnerId == me.Id && i.Status == WorkStatus.Open, ct);
        if (item is null)
        {
            return new(TaskActionStatus.NotFound);
        }

        var minutes = (int)Math.Ceiling((estimateSeconds ?? item.EffectiveEffortSeconds) / 60.0);
        if (start is { } from)
        {
            from = from.ToUniversalTime();
            if (from < now.AddMinutes(-1) || from > now.AddDays(60) || minutes > 24 * 60)
            {
                return new(TaskActionStatus.Invalid, Errors: new() { ["start"] = ["Pick a time from now up to 60 days ahead, for at most a day's work."] });
            }

            dueAt = from.AddMinutes(minutes);
            if (item.DeadlineAt is { } deadline && dueAt > deadline)
            {
                return new(TaskActionStatus.Invalid, Errors: new() { ["start"] = ["That ends after it's needed. Pick an earlier time, or say you can't by then."] });
            }
        }

        if (dueAt <= now || dueAt > now.AddDays(90))
        {
            return new(TaskActionStatus.Invalid, Errors: new() { ["dueAt"] = ["Pick a time from now up to 90 days ahead, and an estimate up to 7 days."] });
        }

        if (await db.Commitments.AnyAsync(c => c.WorkItemId == id && c.State == CommitmentState.Open, ct))
        {
            return new(TaskActionStatus.Conflict);
        }

        if (estimateSeconds is { } estimate)
        {
            item.EffortSeconds = estimate;
        }

        item.UpdatedAt = now;
        var commitment = new Commitment
        {
            OrgId = me.OrgId, WorkItemId = id, CommittedById = me.Id, DueAt = dueAt.ToUniversalTime(),
            EstimateSeconds = item.EffectiveEffortSeconds, State = CommitmentState.Open, CreatedAt = now,
        };
        db.Commitments.Add(commitment);
        db.PlanEvents.Add(new PlanEvent
        {
            OrgId = me.OrgId, WorkItemId = id, UserId = me.Id, ActorId = me.Id, Kind = PlanEventKind.Committed, At = now,
            Changed = estimateSeconds is null ? [] : ["effortSeconds"],
            After = MemberWork.Spans([new SpanDto(commitment.DueAt, commitment.DueAt)]),
        });
        await RepliedAsync(me, id, reply, now, ct);
        await db.SaveChangesAsync(ct);
        if (start is { } at)
        {
            // Pick a time: the held time is let go and the task is placed by hand where they chose (the move replans).
            var moved = await TaskActions.MoveAsync(me, id, new MoveRequest(at, minutes), db, planning, clock, ct, extend: true);
            if (!moved.Ok)
            {
                await MemberWork.ReplanAsync(planning, me.Id, ct, me.Today(clock), MemberWork.LocalDate(commitment.DueAt, me.TimeZone));
            }
        }
        else
        {
            await MemberWork.ReplanAsync(planning, me.Id, ct, me.Today(clock), MemberWork.LocalDate(commitment.DueAt, me.TimeZone));
        }

        return new(TaskActionStatus.Ok, new CommitmentRefDto(commitment.Id, commitment.DueAt, commitment.EstimateSeconds, commitment.State));
    }

    /// <summary>
    /// Can't by then: the reason is required (the person's manager sees it, on Team and in their Needs attention), and
    /// the task goes back to whoever gave it, who decides what happens next. Its time in the person's plan is freed.
    /// </summary>
    public async Task<TaskActionResult<bool>> CantByThenAsync(Actor me, Guid id, string? reason, CancellationToken ct)
    {
        var note = reason?.Trim() ?? "";
        if (note.Length == 0 || note.Length > MoveReasons.MaxNoteLength)
        {
            return new(TaskActionStatus.Invalid, Errors: new() { ["reason"] = [$"Say why in a line, up to {MoveReasons.MaxNoteLength} characters."] });
        }

        var item = await db.WorkItems.SingleOrDefaultAsync(i => i.Id == id && i.OwnerId == me.Id && i.CreatedById != me.Id && i.Status == WorkStatus.Open, ct);
        if (item is null)
        {
            return new(TaskActionStatus.NotFound);
        }

        if (await db.Commitments.AnyAsync(c => c.WorkItemId == id && c.State == CommitmentState.Open, ct))
        {
            return new(TaskActionStatus.Conflict); // accepted already: move it with a reason instead
        }

        var now = clock.GetUtcNow();
        item.OwnerId = item.CreatedById;
        item.UpdatedAt = now;
        db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = id, UserId = me.Id, ActorId = me.Id, Kind = PlanEventKind.CantByThen, Reason = note, At = now });
        await RepliedAsync(me, id, AcceptanceReply.CantByThen, now, ct);
        await db.SaveChangesAsync(ct);
        await MemberWork.ReplanAsync(planning, me.Id, ct, me.Today(clock));
        if (item.OwnerId is { } giver && giver != me.Id)
        {
            await MemberWork.ReplanAsync(planning, giver, ct, me.Today(clock));
        }

        return new(TaskActionStatus.Ok, true);
    }

    /// <summary>The person opened the task or its push: logged once (the first time), never clears anything.</summary>
    public async Task<bool> SeenAsync(Actor me, Guid id, string via, CancellationToken ct)
    {
        if (!await AttentionItems.ToAccept(db, me).AnyAsync(i => i.Id == id, ct))
        {
            return false;
        }

        var now = clock.GetUtcNow();
        var row = await TrackAsync(me.Id, id, now, ct);
        if (row.SeenAt is null)
        {
            row.SeenAt = now;
            row.SeenVia = via is "push" or "chat" ? via : "app";
            await db.SaveChangesAsync(ct);
        }

        return true;
    }

    /// <summary>The waiting record for the task and person, added (waiting from now) the first time it is needed.</summary>
    public async Task<TaskAcceptance> TrackAsync(Guid userId, Guid workItemId, DateTimeOffset now, CancellationToken ct)
    {
        var row = db.TaskAcceptances.Local.FirstOrDefault(a => a.WorkItemId == workItemId && a.UserId == userId)
            ?? await db.TaskAcceptances.SingleOrDefaultAsync(a => a.WorkItemId == workItemId && a.UserId == userId, ct);
        if (row is null)
        {
            row = new TaskAcceptance { WorkItemId = workItemId, UserId = userId, WaitingSince = now };
            db.TaskAcceptances.Add(row);
        }

        return row;
    }

    private async Task RepliedAsync(Actor me, Guid id, AcceptanceReply reply, DateTimeOffset now, CancellationToken ct)
    {
        var row = await TrackAsync(me.Id, id, now, ct);
        row.Reply = reply;
        row.RepliedAt = now;
        row.TokenExpiresAt = null;
        // The push asking for it, if still waiting in the outbox, is no longer needed.
        await db.Notifications.Where(n => n.UserId == me.Id && n.Key == $"accept:{id}" && n.Outcome == NotificationOutcome.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Outcome, NotificationOutcome.Stale).SetProperty(n => n.SentAt, now), ct);
    }

    // ---------- the push's Accept button ----------

    /// <summary>A fresh single-use token for the push's Accept button on this task; only its hash is kept.</summary>
    public async Task<string> IssueTokenAsync(Guid userId, Guid workItemId, DateTimeOffset now, CancellationToken ct)
    {
        var row = await TrackAsync(userId, workItemId, now, ct);
        var token = Base64Url(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        row.TokenHash = CheckInService.Hash(token);
        row.TokenExpiresAt = now + TokenLifetime;
        return token;
    }

    /// <summary>
    /// Accept from the push: the task is taken at the end of its time in the plan, as Kept placed it. The token is
    /// claimed first, atomically, so it works once. Run with the token's org in scope.
    /// </summary>
    public async Task<CheckInAnswer> AnswerAsync(Guid acceptanceId, string action, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var row = await db.TaskAcceptances.AsNoTracking().SingleOrDefaultAsync(a => a.Id == acceptanceId, ct);
        if (row is null)
        {
            return new(CheckInAnswerStatus.NotFound);
        }

        var person = await NotifyPerson.LoadAsync(db, row.UserId, ct);
        var text = new NotificationText(person.Language, person.Zone);
        var url = $"/today?attention=a:{row.WorkItemId}";
        if (action != "accept")
        {
            return new(CheckInAnswerStatus.Invalid, Url: url);
        }

        // Claimed by clearing its expiry: the hash stays, so a second press finds it and hears "already answered".
        var claimed = await db.TaskAcceptances.Where(a => a.Id == acceptanceId && a.TokenExpiresAt > now && a.RepliedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.TokenExpiresAt, (DateTimeOffset?)null), ct);
        if (claimed == 0)
        {
            return new(CheckInAnswerStatus.Gone, text.S("r:used"), url);
        }

        var me = new Actor(row.UserId, row.OrgId, person.ZoneId, IsManager: false, IsAdmin: false);
        var due = await PlannedEndAsync(row.UserId, row.WorkItemId, now, ct);
        var result = due is { } d ? await CommitAsync(me, row.WorkItemId, d, null, AcceptanceReply.Accepted, ct) : null;
        return result is { Ok: true, Value: { } c }
            ? new(CheckInAnswerStatus.Ok, text.S("r:accepted", text.When(c.DueAt, now)), url)
            : new(CheckInAnswerStatus.Failed, text.S("r:couldNot"), url);
    }

    /// <summary>When the task's planned time ends (its last upcoming block), or null when it isn't in the plan.</summary>
    public async Task<DateTimeOffset?> PlannedEndAsync(Guid userId, Guid workItemId, DateTimeOffset now, CancellationToken ct) =>
        await db.ScheduledBlocks.AsNoTracking().Where(b => b.UserId == userId && b.WorkItemId == workItemId && b.End > now)
            .MaxAsync(b => (DateTimeOffset?)b.End, ct);

    internal static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
