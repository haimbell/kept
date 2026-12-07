using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Kept.Api.Member;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Api.Sources.Slack;
using Kept.Core.Calendar;
using Kept.Core.Notifications;
using Kept.Core.Planning;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Notifications;

/// <summary>What a check-in is about right now, before it is saved.</summary>
public sealed record CheckInCandidate(CheckInKind Kind, string Key, Guid Task, string Title, DateTimeOffset Start, DateTimeOffset End,
    Guid? Next = null, string? NextTitle = null, DateTimeOffset? NextStart = null, DateTimeOffset? NextEnd = null, DateTimeOffset? Proposed = null);

/// <summary>A planned block of one of the person's own open tasks (back-to-back parts joined).</summary>
public sealed record PlannedSpan(Guid Task, string Title, DateTimeOffset Start, DateTimeOffset End);

/// <summary>The task whose clock is running: since when, and when its estimate runs out (time logged before counts).</summary>
public sealed record RunningClock(Guid Task, string Title, DateTimeOffset Since, DateTimeOffset Due);

public enum CheckInAnswerStatus
{
    Ok = 0,

    /// <summary>No such token.</summary>
    NotFound = 1,

    /// <summary>Already answered, replaced or expired: the token works once.</summary>
    Gone = 2,

    /// <summary>Not an answer this check-in has.</summary>
    Invalid = 3,

    /// <summary>The answer was taken but the task couldn't be changed that way; open Kept.</summary>
    Failed = 4,
}

/// <param name="Text">What happened, in the person's words ("✓ Started 09:32").</param>
/// <param name="Url">Where Kept shows it.</param>
public sealed record CheckInAnswer(CheckInAnswerStatus Status, string? Text = null, string? Url = null);

/// <summary>
/// Check-ins: Kept asks about the person's own planned task blocks and waits for their answer.
/// <list type="bullet">
/// <item>Block start (nothing of theirs running): "Acme renewal prep — starting now?" Start / In 15 min / Skip today.</item>
/// <item>Planned end, when they started it and it is still running: "Done with Acme renewal prep?" Done / Need 30 more / Move to later.</item>
/// <item>Running late, when a started block ran a few minutes past its end and the next block is due: "Running over — push Globex
/// reply to 10:45?" Yes / Pick another time (opens Kept).</item>
/// <item>Past its estimate, when it was started outside any planned block (or on another day): "Done with Acme renewal prep?",
/// once per run, with the same answers as at a block's end.</item>
/// </list>
/// Only blocks of the person's own open tasks (never constants or meetings), only while they are working (their zone
/// and week, not on leave), at most one pending at a time: a newer one replaces the older, and one that stopped being
/// true (started, finished or moved in Kept) closes by itself. Each moment is asked about once. Answers run the
/// task panel's own actions (<see cref="TaskActions"/>), so the plan and history change exactly as they would there,
/// and Start and Done record the actual time.
/// </summary>
public sealed class CheckInService(KeptDbContext db, PlanningService planning, SlackDm slack, TimeProvider clock, ILogger<CheckInService> log)
{
    /// <summary>A block's start is asked about within this long after it.</summary>
    public static readonly TimeSpan StartGrace = TimeSpan.FromMinutes(10);

    /// <summary>A block's end is asked about within this long after it.</summary>
    public static readonly TimeSpan EndGrace = TimeSpan.FromMinutes(30);

    /// <summary>A started block this long past its end, with the next block due, is running over.</summary>
    public static readonly TimeSpan LateAfter = TimeSpan.FromMinutes(5);

    /// <summary>A task asked about is not asked about again this soon, unless the person asked for it ("In 15 min", "Need 30 more", "Yes").</summary>
    public static readonly TimeSpan Repeat = TimeSpan.FromMinutes(45);

    private static readonly Dictionary<CheckInKind, string[]> Answers = new()
    {
        [CheckInKind.Start] = ["start", "later15", "skip"],
        [CheckInKind.End] = ["done", "more30", "later"],
        [CheckInKind.Late] = ["push"],
    };

    /// <summary>The answers that ask for the same question again later.</summary>
    private static readonly string[] AskAgain = ["later15", "more30", "push"];

    public static bool IsAnswer(CheckInKind kind, string action) => Answers[kind].Contains(action);

    /// <summary>
    /// One pass for one person (from the notify job): closes what is no longer true or has expired, and when there is
    /// something new to ask and they can be reached, saves the check-in and queues it in the outbox. Returns it, or null.
    /// </summary>
    public async Task<CheckIn?> TickAsync(NotifyPerson person, bool wanted, DateTimeOffset now, CancellationToken ct)
    {
        var pending = await db.CheckIns.Where(c => c.UserId == person.Id && c.State == CheckInState.Pending).ToListAsync(ct);
        var running = await RunningAsync(person.Id, ct);
        foreach (var p in pending.ToList())
        {
            if (!wanted || p.ExpiresAt <= now || !await StillTrueAsync(p, running?.Task, ct))
            {
                await CloseAsync(p, CheckInState.Expired, person, ct);
                pending.Remove(p);
            }
        }

        if (!wanted)
        {
            await db.SaveChangesAsync(ct);
            return null;
        }

        var away = await db.CalendarEvents.AnyAsync(e => e.UserId == person.Id && e.Kind == CalendarEventKind.Leave && e.Start <= now && e.End > now, ct);
        var candidate = away || !person.Working(now) ? null : Detect(await SpansAsync(person.Id, now, ct), running, now);
        if (candidate is null || pending.Any(p => p.Key == candidate.Key) || await AskedAsync(person.Id, candidate, now, ct))
        {
            await db.SaveChangesAsync(ct);
            return null;
        }

        // One at a time: the newest question replaces what was still waiting.
        foreach (var p in pending)
        {
            await CloseAsync(p, CheckInState.Superseded, person, ct);
        }

        var text = new NotificationText(person.Language, person.Zone);
        var checkIn = new CheckIn
        {
            UserId = person.Id,
            Kind = candidate.Kind,
            Key = candidate.Key,
            WorkItemId = candidate.Task,
            BlockStart = candidate.Start,
            BlockEnd = candidate.End,
            NextWorkItemId = candidate.Next,
            NextStart = candidate.NextStart,
            NextEnd = candidate.NextEnd,
            ProposedAt = candidate.Proposed,
            CreatedAt = now,
            ExpiresAt = candidate.Kind switch
            {
                CheckInKind.Start => candidate.End > now.AddMinutes(15) ? Min(candidate.End, now.AddHours(2)) : now.AddMinutes(15),
                CheckInKind.End => now.AddMinutes(90),
                _ => now.AddHours(1),
            },
        };
        db.CheckIns.Add(checkIn);
        var (title, body) = Words(checkIn, candidate.Title, candidate.NextTitle, text, now);
        db.Notifications.Add(new Notification
        {
            UserId = person.Id,
            Type = NotificationType.CheckIn,
            Key = $"checkin:{checkIn.Id}",
            Title = NotificationText.Clip(title, Notification.MaxTitleLength),
            Body = NotificationText.Clip(body, Notification.MaxBodyLength),
            Url = UrlOf(checkIn),
            At = now,
            CreatedAt = now,
        });
        await db.SaveChangesAsync(ct);
        return checkIn;
    }

    /// <summary>
    /// What to ask now, from the person's planned spans and the task whose clock is running (if any). Pure, so the
    /// rules are tested on their own: a running task just past its block's end is End; a few minutes later with the
    /// next block due it is Late; a running task with no block under it is End once its estimate runs out; otherwise a
    /// block that just started is Start.
    /// </summary>
    public static CheckInCandidate? Detect(IReadOnlyList<PlannedSpan> spans, RunningClock? clock, DateTimeOffset now)
    {
        var running = clock?.Task;
        // Only a block the run overlaps is "its" block: one that ended before it started says nothing about it.
        if (clock is { Task: var r } && spans.LastOrDefault(s => s.Task == r && s.Start <= now && s.End > clock.Since) is { } current)
        {
            if (current.End > now)
            {
                return null; // under way, as planned
            }

            // Just past the end it asks whether it's done; still going a few minutes later with the next block due, it's running over.
            var next = spans.FirstOrDefault(s => s.Task != r && s.Start >= current.End.AddMinutes(-1) && s.Start <= now && s.End > now);
            if (next is not null && now >= current.End + LateAfter)
            {
                var proposed = Ceil5(now.AddMinutes(15));
                return new CheckInCandidate(CheckInKind.Late, $"late:{r:N}:{next.Task:N}:{Stamp(next.Start)}", r, current.Title, current.Start, current.End,
                    next.Task, next.Title, next.Start, next.End, proposed);
            }

            return current.End > now - EndGrace
                ? new CheckInCandidate(CheckInKind.End, $"end:{r:N}:{Stamp(current.End)}", r, current.Title, current.Start, current.End)
                : null;
        }

        // Started outside the plan (another time, another day): asked by the clock, once per run.
        if (clock is not null && now >= clock.Due)
        {
            return new CheckInCandidate(CheckInKind.End, $"run:{clock.Task:N}:{Stamp(clock.Since)}", clock.Task, clock.Title, clock.Since, clock.Due);
        }

        var starting = spans.LastOrDefault(s => s.Start <= now && s.Start > now - StartGrace && s.End > now && s.Task != running);
        return starting is null ? null
            : new CheckInCandidate(CheckInKind.Start, $"start:{starting.Task:N}:{Stamp(starting.Start)}", starting.Task, starting.Title, starting.Start, starting.End);
    }

    /// <summary>The person's own open tasks' blocks from three hours ago to now, back-to-back parts of one task joined.</summary>
    public async Task<List<PlannedSpan>> SpansAsync(Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        var until = now.AddMinutes(1);
        var from = now.AddHours(-3);
        var blocks = await db.ScheduledBlocks.AsNoTracking()
            .Where(b => b.UserId == userId && b.WorkItemId != null && b.End > from && b.Start <= until)
            .Join(db.WorkItems.Where(w => w.OwnerId == userId && w.Status == WorkStatus.Open), b => b.WorkItemId, w => (Guid?)w.Id,
                (b, w) => new { Task = w.Id, w.Title, b.Start, b.End })
            .OrderBy(b => b.Start).ToListAsync(ct);
        var spans = new List<PlannedSpan>();
        foreach (var b in blocks)
        {
            if (spans.Count > 0 && spans[^1] is var last && last.Task == b.Task && b.Start <= last.End.AddMinutes(1))
            {
                spans[^1] = last with { End = b.End > last.End ? b.End : last.End };
            }
            else
            {
                spans.Add(new PlannedSpan(b.Task, b.Title, b.Start, b.End));
            }
        }

        return spans;
    }

    private async Task<RunningClock?> RunningAsync(Guid userId, CancellationToken ct)
    {
        var entry = await db.TimeEntries.AsNoTracking().Where(e => e.UserId == userId && e.End == null && e.WorkItemId != null)
            .OrderByDescending(e => e.Start).FirstOrDefaultAsync(ct);
        if (entry?.WorkItemId is not { } id || await db.WorkItems.AsNoTracking().SingleOrDefaultAsync(w => w.Id == id, ct) is not { } task)
        {
            return null;
        }

        // The estimate as the planner sees it: an open commitment's, else the task's.
        var committed = await db.Commitments.AsNoTracking().Where(c => c.WorkItemId == id && c.State == CommitmentState.Open)
            .OrderBy(c => c.CreatedAt).Select(c => c.EstimateSeconds).FirstOrDefaultAsync(ct);
        var estimate = TimeSpan.FromSeconds(committed > 0 ? committed : task.EffectiveEffortSeconds);
        var before = await db.TimeEntries.AsNoTracking().Where(e => e.UserId == userId && e.WorkItemId == id && e.End != null && e.Start < entry.Start)
            .Select(e => new { e.Start, e.End }).ToListAsync(ct);
        var logged = before.Aggregate(TimeSpan.Zero, (sum, e) => sum + (e.End!.Value - e.Start));
        var left = estimate - logged;
        return new RunningClock(id, task.Title, entry.Start, entry.Start + (left > TimeSpan.Zero ? left : TimeSpan.Zero));
    }

    /// <summary>Asked about this already: the same moment ever, or the same task lately unless the answer asked for it again.</summary>
    private async Task<bool> AskedAsync(Guid userId, CheckInCandidate c, DateTimeOffset now, CancellationToken ct)
    {
        var since = now - Repeat;
        return await db.CheckIns.AnyAsync(x => x.UserId == userId && (x.Key == c.Key
            || (x.WorkItemId == c.Task && x.Kind == c.Kind && x.CreatedAt > since && (x.Answer == null || !AskAgain.Contains(x.Answer)))), ct);
    }

    private async Task<bool> StillTrueAsync(CheckIn c, Guid? running, CancellationToken ct)
    {
        var open = await db.WorkItems.AnyAsync(w => w.Id == c.WorkItemId && w.OwnerId == c.UserId && w.Status == WorkStatus.Open, ct);
        return open && c.Kind switch
        {
            CheckInKind.Start => running != c.WorkItemId,
            CheckInKind.End => running == c.WorkItemId,
            _ => running == c.WorkItemId && c.NextWorkItemId is { } next
                && await db.WorkItems.AnyAsync(w => w.Id == next && w.Status == WorkStatus.Open, ct),
        };
    }

    // ---------- delivery ----------

    /// <summary>A new single-use token for the check-in; only its hash is kept.</summary>
    public static string IssueToken(CheckIn c)
    {
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        c.TokenHash = Hash(token);
        return token;
    }

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>The push: the question, the plan line, and the answer buttons with the token.</summary>
    public static PushPayload Push(CheckIn c, Notification n, string token, NotificationText text) => new(n.Title, n.Body, n.Url, "kept-checkin", NotificationType.CheckIn)
    {
        Token = token,
        Actions = c.Kind == CheckInKind.Late
            ? [new PushAction("push", text.S("a:push")), new PushAction("pick", text.S("a:pick"), n.Url)]
            : [.. Answers[c.Kind].Select(a => new PushAction(a, text.S($"a:{a}")))],
    };

    /// <summary>The Slack DM: the question and the plan line, with buttons when Slack can reach Kept, else a link to answer in Kept.</summary>
    public (string Text, JsonArray Blocks) Slack(CheckIn c, Notification n, string token, NotificationText text)
    {
        var blocks = new JsonArray(SlackDm.Section(n.Title), SlackDm.Context(n.Body));
        var link = slack.Link(n.Url);
        if (slack.Interactive)
        {
            var buttons = new JsonArray();
            var first = true;
            foreach (var a in Answers[c.Kind])
            {
                buttons.Add(SlackDm.Button($"kept:{a}", text.S($"a:{a}"), token, primary: first));
                first = false;
            }

            if (c.Kind == CheckInKind.Late && link is not null)
            {
                buttons.Add(SlackDm.Button("kept:open", text.S("a:pick"), url: link));
            }

            blocks.Add(new JsonObject { ["type"] = "actions", ["block_id"] = $"kept-checkin-{c.Id:N}", ["elements"] = buttons });
        }
        else if (link is not null)
        {
            blocks.Add(SlackDm.LinkContext(link, text.S("answerInKept")));
        }

        return (n.Title, blocks);
    }

    /// <summary>A delivered DM after the question closed: the question, and what happened instead of the buttons.</summary>
    private async Task UpdateSlackAsync(CheckIn c, string outcome, NotifyPerson person, CancellationToken ct)
    {
        if (c.SlackChannel is null || c.SlackTs is null)
        {
            return;
        }

        var title = await db.Notifications.AsNoTracking().Where(n => n.UserId == c.UserId && n.Key == $"checkin:{c.Id}").Select(n => n.Title).FirstOrDefaultAsync(ct)
            ?? new NotificationText(person.Language, person.Zone).S("openKept");
        await slack.UpdateAsync(new SlackPosted(c.SlackChannel, c.SlackTs), $"{title} {outcome}", new JsonArray(SlackDm.Section(title), SlackDm.Context(outcome)), ct);
    }

    private async Task CloseAsync(CheckIn c, CheckInState state, NotifyPerson person, CancellationToken ct)
    {
        c.State = state;
        await UpdateSlackAsync(c, new NotificationText(person.Language, person.Zone).S("r:closed"), person, ct);
    }

    // ---------- answers ----------

    /// <summary>
    /// The person's answer (from a push button, a Slack button, or Kept). The check-in is claimed first, atomically, so
    /// a token works once even when two clicks race; then the task action runs and a Slack DM shows what happened.
    /// Run with the check-in's org in scope.
    /// </summary>
    public async Task<CheckInAnswer> AnswerAsync(Guid checkInId, string action, string via, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var c = await db.CheckIns.AsNoTracking().SingleOrDefaultAsync(x => x.Id == checkInId, ct);
        if (c is null)
        {
            return new(CheckInAnswerStatus.NotFound);
        }

        var person = await NotifyPerson.LoadAsync(db, c.UserId, ct);
        var text = new NotificationText(person.Language, person.Zone);
        if (!IsAnswer(c.Kind, action))
        {
            return new(CheckInAnswerStatus.Invalid, Url: UrlOf(c));
        }

        var claimed = await db.CheckIns.Where(x => x.Id == checkInId && x.State == CheckInState.Pending && x.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, CheckInState.Answered).SetProperty(x => x.Answer, action)
                .SetProperty(x => x.AnsweredAt, now).SetProperty(x => x.AnsweredVia, via), ct);
        if (claimed == 0)
        {
            return new(CheckInAnswerStatus.Gone, text.S("r:used"), UrlOf(c));
        }

        var me = new Actor(c.UserId, c.OrgId, person.ZoneId, IsManager: false, IsAdmin: false);
        string? reply;
        try
        {
            reply = await RunAsync(c, action, me, text, now, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "Check-in answer {Action} failed", action);
            db.ChangeTracker.Clear();
            reply = null;
        }

        var status = reply is null ? CheckInAnswerStatus.Failed : CheckInAnswerStatus.Ok;
        reply ??= text.S("r:couldNot");
        await UpdateSlackAsync(c, reply, person, ct);
        // The question was answered: its push (if still waiting in the outbox) is no longer needed.
        await db.Notifications.Where(n => n.UserId == c.UserId && n.Key == $"checkin:{c.Id}" && n.Outcome == NotificationOutcome.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Outcome, NotificationOutcome.Stale).SetProperty(n => n.SentAt, now), ct);
        return new(status, reply, UrlOf(c));
    }

    /// <summary>Runs the answer as the task panel would; the reply line, or null when the task couldn't be changed that way.</summary>
    private async Task<string?> RunAsync(CheckIn c, string action, Actor me, NotificationText text, DateTimeOffset now, CancellationToken ct)
    {
        var task = c.WorkItemId;
        var minutes = Math.Max(5, (int)Math.Round((c.BlockEnd - c.BlockStart).TotalMinutes));
        switch (action)
        {
            case "start":
                var started = await TaskActions.StartAsync(me, task, db, now, ct);
                return started.Ok ? text.S("r:start", text.When(started.Value, now)) : null;

            case "later15":
            {
                var at = Minute(now.AddMinutes(15));
                // Not started, so the whole block moves, not just what is left of it.
                var moved = await TaskActions.MoveAsync(me, task, new MoveRequest(at, minutes), db, planning, clock, ct, extend: true);
                if (moved.Ok)
                {
                    return text.S("r:later15", text.When(at, now));
                }

                // Past its window a move needs a reason: back into the plan after then instead.
                return moved.Status == TaskActionStatus.Invalid && (await TaskActions.NotDoneAsync(me, task, db, planning, clock, ct, at)).Ok
                    ? text.S("r:after", text.When(at, now)) : null;
            }

            case "skip":
            {
                var local = TimeZoneInfo.ConvertTime(now, me.TimeZone);
                var tomorrow = new DateTimeOffset(local.Date.AddDays(1), me.TimeZone.GetUtcOffset(local.Date.AddDays(1))).ToUniversalTime();
                return (await TaskActions.NotDoneAsync(me, task, db, planning, clock, ct, tomorrow)).Ok ? text.S("r:skip") : null;
            }

            case "done":
                return (await TaskActions.DoneAsync(me, task, db, planning, clock, ct)).Ok ? text.S("r:done", text.When(now, now)) : null;

            case "more30":
            {
                var extended = await TaskActions.MoveAsync(me, task, new MoveRequest(now, 30), db, planning, clock, ct, extend: true);
                return extended.Ok ? text.S("r:more30", text.When(extended.Value!.Placed.End, now)) : null;
            }

            case "later":
                return (await TaskActions.NotDoneAsync(me, task, db, planning, clock, ct)).Ok ? text.S("r:later") : null;

            case "push" when c.NextWorkItemId is { } next:
            {
                var at = c.ProposedAt is { } p && p > now ? p : Minute(now);
                var length = c.NextStart is { } ns && c.NextEnd is { } ne ? Math.Max(5, (int)Math.Round((ne - ns).TotalMinutes)) : (int?)null;
                // The next one hasn't started: all of its block moves.
                var moved = await TaskActions.MoveAsync(me, next, new MoveRequest(at, length), db, planning, clock, ct, extend: length is not null);
                if (!moved.Ok)
                {
                    return null;
                }

                var title = await db.WorkItems.AsNoTracking().Where(w => w.Id == next).Select(w => w.Title).SingleAsync(ct);
                return text.S("r:push", NotificationText.Clip(title, 60), text.When(at, now));
            }

            default:
                return null;
        }
    }

    // ---------- words ----------

    public static (string Title, string Body) Words(CheckIn c, string title, string? nextTitle, NotificationText text, DateTimeOffset now)
    {
        var t = NotificationText.Clip(title, 80);
        return c.Kind switch
        {
            CheckInKind.Start => (text.S("ciStart", t), text.S("ciStartBody", text.When(c.BlockStart, now), text.When(c.BlockEnd, now))),
            // Asked by the clock: when it started and how long it was meant to take, not a plan it never had.
            CheckInKind.End when c.Key.StartsWith("run:", StringComparison.Ordinal) =>
                (text.S("ciEnd", t), text.S("ciRunBody", text.When(c.BlockStart, now), (int)Math.Round((c.BlockEnd - c.BlockStart).TotalMinutes))),
            CheckInKind.End => (text.S("ciEnd", t), text.S("ciEndBody", text.When(c.BlockEnd, now))),
            _ => (text.S("ciLate", NotificationText.Clip(nextTitle ?? "", 60), text.When(c.ProposedAt ?? now, now)), text.S("ciLateBody", t, text.When(c.BlockEnd, now))),
        };
    }

    /// <summary>Where a tap opens: the task (the next one, for Late) on Today, where the panel has every action.</summary>
    public static string UrlOf(CheckIn c) => $"/today?task={(c.Kind == CheckInKind.Late && c.NextWorkItemId is { } n ? n : c.WorkItemId)}";

    private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyyMMddHHmm", System.Globalization.CultureInfo.InvariantCulture);

    private static DateTimeOffset Minute(DateTimeOffset at) => new(at.UtcTicks - at.UtcTicks % TimeSpan.TicksPerMinute, TimeSpan.Zero);

    private static DateTimeOffset Ceil5(DateTimeOffset at)
    {
        var step = TimeSpan.FromMinutes(5).Ticks;
        var ticks = at.UtcTicks % step == 0 ? at.UtcTicks : at.UtcTicks + step - at.UtcTicks % step;
        return new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
