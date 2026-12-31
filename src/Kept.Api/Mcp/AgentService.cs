using System.Globalization;
using Kept.Api.Acceptance;
using Kept.Api.Agents;
using Kept.Api.Attention;
using Kept.Api.Member;
using Kept.Api.Planning;
using Kept.Api.Search;
using Kept.Api.Sources.GitHub;
using Kept.Api.Tasks;
using Kept.Core.Calendar;
using Kept.Core.Intake;
using Kept.Core.Notifications;
using Kept.Core.People;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;

namespace Kept.Api.Mcp;

/// <summary>
/// What the MCP tools do, on the same application services as the web app (PlanningService, the scheduler, search,
/// task access rules). Every write replans the affected week and says what moved, so nothing changes silently.
/// </summary>
public sealed class AgentService(KeptDbContext db, PlanningService planning, PlanViewBuilder views, IScheduler scheduler, SearchService search, AcceptanceService acceptance,
    GitHubLinkedWork links, PlanChangeService changes, FrameMissService misses, TimeProvider clock)
{
    // ---------- Reading the plan ----------

    public async Task<string> PlanAsync(McpContext c, string? range, string? date)
    {
        var t = c.Text;
        var day = ParseDay(c, date) ?? t.Today;
        var outcome = await planning.PlanAsync(c.Me.Id, day);
        if (range is "week" or "this_week" or "thisWeek")
        {
            var week = await views.WeekAsync(outcome);
            var planned = week.Days.Sum(d => d.Summary.PlannedMinutes + d.Summary.ShoulderMinutes);
            var available = week.Days.Sum(d => d.Summary.AvailableMinutes);
            var lines = new List<string> { t.T("weekHeader", t.Day(week.Start), t.Duration(planned), t.Duration(available)) };
            foreach (var d in week.Days)
            {
                lines.Add(d.Summary.WorkingMinutes == 0
                    ? t.T("dayOff", t.Day(d.Date))
                    : t.T("weekDay", t.Day(d.Date), t.Duration(d.Summary.PlannedMinutes + d.Summary.ShoulderMinutes),
                        d.Events.Count(e => e.Kind == Core.Calendar.CalendarEventKind.Meeting), t.Duration(d.Summary.FreeMinutes))
                      + (d.Events.Where(e => e.AllDay && e.Kind.IsOff()).Select(e => e.Title).ToList() is { Count: > 0 } off ? t.T("weekOff", string.Join(", ", off)) : ""));
            }

            lines.AddRange(ReportLines(t, week.Report));
            return string.Join("\n", lines);
        }

        var view = await views.DayAsync(outcome, day);
        return string.Join("\n", DayLines(t, view));
    }

    private static IEnumerable<string> DayLines(McpText t, DayDto view)
    {
        if (view.Summary.WorkingMinutes == 0 && view.Blocks.Count == 0 && view.Events.Count == 0)
        {
            yield return t.T("dayOff", t.Day(view.Date));
            yield break;
        }

        yield return t.T("dayHeader", t.Day(view.Date), t.Duration(view.Summary.PlannedMinutes + view.Summary.ShoulderMinutes), t.Duration(view.Summary.FreeMinutes));
        foreach (var e in view.Events.Where(e => e.AllDay))
        {
            // Said first: an all-day event that blocks is why a day has no free time.
            yield return t.T(e.Kind.IsOff() ? "allDayBlocks" : "allDayNote", e.Title);
        }

        var items = new List<(DateTimeOffset Start, string Line)>();
        items.AddRange(view.Events.Where(e => !e.AllDay).Select(e => (e.Start, t.T("meeting", t.Range(e.Start, e.End), e.Title))));
        items.AddRange(view.Blocks.Where(b => b.Task is { Done: false } || b.Recurring is not null).Select(b => (b.Start, b.Task is { } task
            ? t.T("block", t.Range(b.Start, b.End), task.Title) + ((task.DeadlineAt ?? task.TargetAt) is { } due ? t.T("due", t.When(due)) : "") + (task.Waiting ? t.T("heldWaiting") : "")
            : t.T("recurring", t.Range(b.Start, b.End), b.Recurring!.Title))));
        items.AddRange(view.Constants.Select(k => (k.Start, k.Name is { } name ? t.T("constant", t.Range(k.Start, k.End), name) : t.T("constantUnnamed", t.Range(k.Start, k.End)))));
        foreach (var item in items.OrderBy(i => i.Start))
        {
            yield return item.Line;
        }

        if (view.Now is { } now)
        {
            yield return now.Kind == "free" ? t.T("nowFree", t.Time(now.End)) : t.T("nowIn", now.Title ?? t.T("busy"), t.Time(now.End));
        }

        foreach (var line in ReportLines(t, view.Report))
        {
            yield return line;
        }
    }

    private static IEnumerable<string> ReportLines(McpText t, ReportDto? report)
    {
        if (report is null)
        {
            yield break;
        }

        if (report.AtRisk.Count > 0)
        {
            yield return t.T("atRisk", t.List(report.AtRisk.Select(r => r.Kind switch
            {
                RiskKind.PastDeadline => t.T("pastDeadline", r.Title, r.DeadlineAt is { } d ? t.When(d) : ""),
                RiskKind.PastTarget => t.T("pastTarget", r.Title, r.TargetAt is { } d ? t.When(d) : ""),
                _ => t.T("notPlaced", r.Title),
            })));
        }

        if (report.NotFitted.Count > 0)
        {
            yield return t.T("notFitted", t.List(report.NotFitted.Select(n => t.T("short", n.Title, t.Duration(n.MissingMinutes)))));
        }
    }

    public sealed record LoadFigures(int Percent, int WorkMinutes, int AvailableMinutes, LoadRange? Range, int NotFitted, int AtRisk);

    private async Task<LoadFigures> LoadOfAsync(Guid userId, DateOnly day)
    {
        var outcome = await planning.PlanAsync(userId, day);
        var work = outcome.Plan.Days.Sum(d => d.MeetingMinutes + d.TaskMinutes + d.ShoulderMinutes);
        var available = outcome.Plan.Days.Sum(d => d.AvailableMinutes);
        var user = outcome.Inputs.User;
        var teams = await db.TeamMembers.Where(m => m.UserId == userId).Select(m => m.TeamId).ToListAsync();
        var targets = await db.LoadTargets.AsNoTracking().ToListAsync();
        var range = LoadTargets.Resolve(targets, userId, user.JobRole, teams, day);
        return new LoadFigures(available == 0 ? 0 : (int)Math.Round(work * 100.0 / available), work, available, range,
            outcome.Plan.Report.NotFitted.Count, outcome.Plan.Report.AtRisk.Count);
    }

    public async Task<string> OverloadAsync(McpContext c)
    {
        var t = c.Text;
        var load = await LoadOfAsync(c.Me.Id, t.Today);
        var (min, max) = load.Range is { } r ? (r.MinPercent, r.MaxPercent) : (50, 80);
        var verdict = load.Percent > max ? t.T("loadOver") : load.Percent < min ? t.T("loadUnder") : t.T("loadOk");
        var text = verdict + " " + t.T("load", load.Percent, t.Duration(load.WorkMinutes), t.Duration(load.AvailableMinutes))
                   + (load.Range is null ? t.T("loadDefault") : t.T("loadRange", min, max));
        if (load.NotFitted > 0)
        {
            text += " " + t.T("loadButShort", t.Tasks(load.NotFitted));
        }

        if (c.User.CreatedAt > clock.GetUtcNow().AddDays(-14))
        {
            text += t.T("calibrating");
        }

        return text;
    }

    public async Task<string> TeamLoadAsync(McpContext c)
    {
        var t = c.Text;
        if (!c.Me.IsManager)
        {
            throw new McpException(t.T("managersOnly"));
        }

        var teamIds = await db.Teams.Where(x => x.ManagerId == c.Me.Id).Select(x => x.Id).ToListAsync();
        var people = await db.TeamMembers.Where(m => teamIds.Contains(m.TeamId) && m.UserId != c.Me.Id).Select(m => m.UserId).Distinct().ToListAsync();
        if (people.Count == 0 && c.Me.IsAdmin)
        {
            people = await db.Users.Where(u => u.OrgId == c.Me.OrgId && u.Id != c.Me.Id).Select(u => u.Id).ToListAsync();
        }

        if (people.Count == 0)
        {
            return t.T("teamNone");
        }

        var names = await db.Users.Where(u => u.OrgId == c.Me.OrgId && people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName);
        var lines = new List<string>();
        foreach (var id in people.Where(names.ContainsKey).OrderBy(id => names[id], StringComparer.CurrentCulture).Take(30))
        {
            // Load numbers only: titles and constants of other people's plans never leave here.
            var load = await LoadOfAsync(id, t.Today);
            var (min, max) = load.Range is { } r ? (r.MinPercent, r.MaxPercent) : (50, 80);
            var line = t.T("teamLine", names[id], load.Percent)
                       + (load.Percent > max ? t.T("teamOver", max) : load.Percent < min ? t.T("teamUnder", min) : "")
                       + (load.NotFitted > 0 ? t.T("teamShort", t.Tasks(load.NotFitted)) : "")
                       + (load.AtRisk > 0 ? t.T("teamRisk", t.Tasks(load.AtRisk)) : "");
            lines.Add(line);
        }

        return string.Join("\n", lines);
    }

    // ---------- Adding work and checking capacity ----------

    public sealed record NewWork(
        string Title, int EffortMinutes, string? Deadline, string? Target, string? Horizon, int? Rank, int? MinBlockMinutes, bool? Splittable,
        string? Notes, string? Tags, string? Person, string? Why = null, string? SourceUrl = null);

    /// <summary>The Created event's reason for work added through MCP; the task panel reads it as the origin "mcp".</summary>
    public const string AddedThroughMcp = "Added through MCP.";

    public async Task<string> AddTaskAsync(McpContext c, NewWork w)
    {
        var t = c.Text;
        if (string.IsNullOrWhiteSpace(w.Title) || w.Title.Trim().Length > 300)
        {
            throw new McpException(t.T("badTitle"));
        }

        // The card leads with this: without it nobody opening the task later knows what it is.
        var why = w.Why?.Trim();
        if (string.IsNullOrEmpty(why) || why.Length > 2000)
        {
            throw new McpException(t.T("needWhy"));
        }

        var sourceUrl = string.IsNullOrWhiteSpace(w.SourceUrl) ? null : w.SourceUrl.Trim();
        if (sourceUrl is not null && (sourceUrl.Length > 2000 || !Uri.TryCreate(sourceUrl, UriKind.Absolute, out var link) || link.Scheme is not ("http" or "https")))
        {
            throw new McpException(t.T("badSourceUrl"));
        }

        var (ownerId, ownerName) = await OwnerAsync(c, w.Person);

        // A GitHub issue or PR already tied to one of the owner's open tasks is that task: no second one.
        var thread = AgentSessionService.ThreadOf(sourceUrl);
        if (thread is not null && (await links.ForThreadAsync(thread, ownerId, default)).OrderByDescending(l => l.HasSource).FirstOrDefault() is { } existing)
        {
            if (!existing.HasSource)
            {
                db.WorkItemSources.Add(new WorkItemSource
                {
                    WorkItemId = existing.WorkItemId, Provider = SignalProviders.GitHub, ExternalId = GitHubLinkedWork.LinkedId(thread), ThreadId = thread,
                    Url = sourceUrl, AddedAt = clock.GetUtcNow(),
                });
                await db.SaveChangesAsync();
            }

            return t.T("alreadyLinked", existing.Title, thread);
        }

        var zone = await ZoneOfAsync(ownerId) ?? c.Text.Zone;
        var item = new WorkItem
        {
            OrgId = c.Me.OrgId,
            OwnerId = ownerId,
            CreatedById = c.Me.Id,
            Title = w.Title.Trim(),
            Notes = string.IsNullOrWhiteSpace(w.Notes) ? why : $"{why}\n\n{w.Notes.Trim()}",
            SourceUrl = sourceUrl,
            DeadlineAt = ParseInstant(c, w.Deadline, zone),
            TargetAt = ParseInstant(c, w.Target, zone),
            Horizon = ParseHorizon(w.Horizon),
            Rank = Math.Clamp(w.Rank ?? WorkItem.DefaultRank, WorkItem.MinRank, WorkItem.MaxRank),
            Splittable = w.Splittable ?? false,
            Tags = [.. (w.Tags ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(x => x.Length <= 40).Distinct().Take(20)],
        };
        var effort = Effort(c, w.EffortMinutes);
        if (ownerId == c.Me.Id)
        {
            item.EffortSeconds = effort * 60;
        }
        else
        {
            item.ManagerEffortSeconds = effort * 60;
        }

        item.MinBlockMinutes = Math.Clamp(w.MinBlockMinutes ?? Math.Min(effort, WorkItem.DefaultMinBlockMinutes), 1, 1440);
        item.TimeClass = item.DeadlineAt is not null || item.TargetAt is not null ? TimeClass.DeadlineBound : TimeClass.Flexible;
        if (item.TargetAt is { } target && item.DeadlineAt is { } deadline && target > deadline)
        {
            item.TargetAt = deadline;
        }

        // Asked for this week (or today) though it's needed later: that is when it should be done by, so missing it is noticed.
        if (ownerId != c.Me.Id && !string.IsNullOrWhiteSpace(w.Horizon) && item.Horizon != Horizon.WhenThereIsRoom && item.TargetAt is null && item.DeadlineAt is { } needed)
        {
            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);
            var week = await planning.LoadAsync(ownerId, day, ReplanMode.Week, default);
            var last = item.Horizon == Horizon.Today ? week.Days.Single(d => d.Date == day).End : week.Days[^1].End;
            var by = week.Working.Where(x => x.Start < last).Select(x => (DateTimeOffset?)x.End).Max();
            item.TargetAt = by > clock.GetUtcNow() && by < needed ? by : last < needed ? last : null;
        }

        var change = await changes.BeginAsync(ownerId, [clock.GetUtcNow()], item.Id, added: true);
        db.WorkItems.Add(item);
        db.PlanEvents.Add(new PlanEvent { OrgId = c.Me.OrgId, WorkItemId = item.Id, ActorId = c.Me.Id, Kind = PlanEventKind.Created, Reason = AddedThroughMcp });
        if (thread is not null)
        {
            // Its GitHub link: agent_started finds it by the issue or PR, and a close or merge suggests done.
            db.WorkItemSources.Add(new WorkItemSource
            {
                WorkItemId = item.Id, Provider = SignalProviders.GitHub, ExternalId = GitHubLinkedWork.LinkedId(thread), ThreadId = thread, Url = sourceUrl,
                Title = item.Title, AddedAt = clock.GetUtcNow(),
            });
        }
        await db.SaveChangesAsync();

        var outcome = await planning.PlanAsync(ownerId, t.Today);
        var who = ownerId == c.Me.Id ? "" : t.T("addedFor", ownerName);
        var placed = outcome.Plan.Blocks.Where(b => b.TaskId == item.Id).OrderBy(b => b.Start).ToList();
        var missing = outcome.Plan.Report.NotFitted.FirstOrDefault(n => n.TaskId == item.Id);
        var doesntFit = (await misses.ListAsync(c.Me, default, item.Id)).FirstOrDefault();
        string text;
        if (doesntFit is not null)
        {
            text = t.T("addedDoesntFit", item.Title, who, DoesntFitText(t, doesntFit)) + " " + t.T("fitHow");
        }
        else if (placed.Count == 0)
        {
            text = t.T("addedNoRoom", item.Title, who, t.Duration(missing?.MissingMinutes ?? effort));
        }
        else
        {
            text = t.T("added", item.Title, who, t.List(placed.Select(b => t.Span(b.Start, b.End))));
            if (missing is not null)
            {
                text += " " + t.T("notFitted", t.T("short", item.Title, t.Duration(missing.MissingMinutes)));
            }
        }

        return text + " " + MovesText(c, outcome.Inputs, outcome.Plan.Report.Moves, item.Id, ownerId) + UndoText(t, await changes.CompleteAsync(change, c.Me));
    }

    /// <summary>"Dana is off until Monday 4 January, so "Test the signup page" can't be done this week. Plan it for …?" Only the reason: never their other work, nor what the time off is.</summary>
    private static string DoesntFitText(McpText t, DoesntFitDto m)
    {
        // The days are the ones of whoever does it.
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(m.TimeZone, out var z) ? z : t.Zone;
        string Dated(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, zone).ToString("dddd d MMMM H:mm", t.Culture);
        var frame = m.Frame switch
        {
            FrameKind.Today => t.T("fitToday"),
            FrameKind.ThisWeek => t.T("fitThisWeek"),
            _ => t.T("fitBy", Dated(m.FrameEnd)),
        };
        return (m.AwayUntil is { } back ? t.T("fitAway", m.Person, back.ToString("dddd d MMMM", t.Culture), m.Title, frame) : t.T("fitNoRoom", m.Person, m.Title, frame))
            + " " + (m.Suggested is { } s ? t.T("fitSuggest", Dated(s.Start)) : t.T("fitNoSuggest"));
    }

    /// <summary>The answer of whoever gave a task that doesn't fit in time: the suggested date, another one, or someone else.</summary>
    private async Task<string> AnswerDoesntFitAsync(McpContext c, string task, FrameMissAnswer answer, string? when, string? person)
    {
        var t = c.Text;
        var item = await FindTaskAsync(c, task);
        var miss = (await misses.ListAsync(c.Me, default, item.Id)).FirstOrDefault() ?? throw new McpException(t.T("notWaiting", item.Title));
        DateOnly? day = null;
        Guid? to = null;
        if (answer == FrameMissAnswer.PickDate)
        {
            // A bare day, or the day of a time, where the person who does it is.
            var zone = TimeZoneInfo.TryFindSystemTimeZoneById(miss.TimeZone, out var z) ? z : t.Zone;
            var at = ParseInstant(c, when, zone, dateMeansStart: true) ?? throw new McpException(t.T("fitNoDate"));
            day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
        }
        else if (answer == FrameMissAnswer.GiveTo)
        {
            to = string.IsNullOrWhiteSpace(person) ? throw new McpException(t.T("fitNoPerson")) : (await OwnerAsync(c, person)).Id;
        }

        var result = await misses.AnswerAsync(c.Me, miss.Id, answer, day, to, default);
        if (result.Status != FrameAnswerStatus.Ok)
        {
            throw new McpException(result.Status switch
            {
                FrameAnswerStatus.NotFound => t.T("notWaiting", item.Title),
                FrameAnswerStatus.NotAllowed => t.T("notAllowed"),
                _ when answer == FrameMissAnswer.GiveTo => t.T("fitNoPerson"),
                _ when answer == FrameMissAnswer.PickDate => t.T("fitNoDate"),
                _ => t.T("fitNoSuggestion", item.Title),
            });
        }

        if (result.StillDoesntFit is { } still)
        {
            return t.T("fitStill", DoesntFitText(t, still));
        }

        var owner = await db.WorkItems.Where(i => i.Id == item.Id).Join(db.Users, i => i.OwnerId, u => (Guid?)u.Id, (i, u) => u.DisplayName).SingleAsync();
        return t.T("fitPlanned", item.Title, owner, result.Placed.Count == 0 ? t.T("notPlannedYet") : t.List(result.Placed.Select(p => t.Span(p.Start, p.End))));
    }

    public async Task<string> CheckCapacityAsync(McpContext c, int effortMinutes, string? deadline, string? person, int? minBlockMinutes, bool? splittable)
    {
        var t = c.Text;
        var (ownerId, ownerName) = await OwnerAsync(c, person);
        var zone = await ZoneOfAsync(ownerId) ?? t.Zone;
        var effort = Effort(c, effortMinutes);
        var due = ParseInstant(c, deadline, zone);
        var candidate = new SchedTask
        {
            Id = Guid.CreateVersion7(),
            TimeClass = due is null ? TimeClass.Flexible : TimeClass.DeadlineBound,
            RemainingMinutes = effort,
            MinBlockMinutes = Math.Clamp(minBlockMinutes ?? Math.Min(effort, WorkItem.DefaultMinBlockMinutes), 1, 1440),
            Splittable = splittable ?? false,
            Horizon = Horizon.ThisWeek,
            Rank = WorkItem.DefaultRank,
            DeadlineAt = due,
            CreatedAt = clock.GetUtcNow(),
        };
        var (inputs, fit) = await planning.FitAsync(ownerId, t.Today, candidate);
        var plan = scheduler.Plan(inputs.Request);
        var work = plan.Days.Sum(d => d.MeetingMinutes + d.TaskMinutes + d.ShoulderMinutes);
        var available = plan.Days.Sum(d => d.AvailableMinutes);
        var capacity = ownerId == c.Me.Id
            ? t.T("youCapacity", t.Duration(work), t.Duration(available))
            : t.T("capacity", ownerName, t.Duration(work), t.Duration(available));
        var before = due is { } d ? t.T("fitsBefore", t.When(d)) : "";
        var text = fit.Fits
            ? t.T("fits", before, t.List(fit.Placement.Select(p => t.Span(p.Start, p.End)))) + " " + MovesText(c, inputs, fit.Moves, candidate.Id, ownerId)
            : t.T("fitsNot", before, t.Duration(fit.MissingMinutes));
        return text + " " + capacity;
    }

    /// <summary>"Research part 2 moves to Thursday 15:10." Titles of someone else's tasks show only if the caller asked for them.</summary>
    private static string MovesText(McpContext c, PlanInputs inputs, IReadOnlyList<PlanMove> moves, Guid subject, Guid ownerId)
    {
        var t = c.Text;
        string Title(PlanMove m)
        {
            if (m.TaskId is { } id && inputs.Tasks.TryGetValue(id, out var task))
            {
                return ownerId == c.Me.Id || task.CreatedById == c.Me.Id ? $"\"{task.Title}\"" : t.T("busy");
            }

            return m.RecurringId is { } r && inputs.Recurring.TryGetValue(r, out var rec) && ownerId == c.Me.Id ? $"\"{rec.Title}\"" : t.T("someRecurring");
        }

        var lines = moves.Where(m => m.TaskId != subject && m.Kind != MoveKind.Added).Take(8).Select(m => m.Kind switch
        {
            MoveKind.Unscheduled => t.T("unscheduled", Title(m)),
            MoveKind.Shrunk => t.T("shrunk", Title(m)),
            _ => t.T("moves", Title(m), m.After.Count > 0 ? t.When(m.After[0].Start) : t.T("notPlannedYet")),
        }).ToList();
        return lines.Count == 0 ? t.T("nothingMoves") : string.Join(" ", lines);
    }

    // ---------- Changing work ----------

    public async Task<string> MoveAsync(McpContext c, string task, string to, string? reason)
    {
        var t = c.Text;
        var item = await FindTaskAsync(c, task);
        if (!c.Me.CanEdit(item))
        {
            throw new McpException(t.T("notAllowed"));
        }

        var ownerId = item.OwnerId ?? c.Me.Id;
        var zone = await ZoneOfAsync(ownerId) ?? t.Zone;
        var start = ParseInstant(c, to, zone, dateMeansStart: true)!.Value;
        var window = item.DeadlineAt ?? item.TargetAt;
        var past = window is { } w && start >= w;
        if (past && string.IsNullOrWhiteSpace(reason))
        {
            throw new McpException(t.T("needsReason", item.Title, t.When(window!.Value)));
        }

        var change = await changes.BeginAsync(ownerId, [clock.GetUtcNow(), start], item.Id, refresh: true);
        var changed = new List<string> { "notBefore" };
        item.NotBefore = start;
        if (past)
        {
            // The move happens; the window moves with it, and the reason is on record for the manager.
            var endOfDay = Kept.Core.Scheduling.PlanningCalendar.At(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, zone).DateTime).AddDays(1), TimeOnly.MinValue, zone);
            if (item.TargetAt is not null)
            {
                item.TargetAt = endOfDay;
                changed.Add("targetAt");
            }

            if (item.DeadlineAt is not null)
            {
                item.DeadlineAt = endOfDay;
                changed.Add("deadlineAt");
            }
        }

        item.UpdatedAt = clock.GetUtcNow();
        db.PlanEvents.Add(new PlanEvent
        {
            OrgId = c.Me.OrgId, WorkItemId = item.Id, ActorId = c.Me.Id, Kind = past ? PlanEventKind.MovedPastWindow : PlanEventKind.Moved,
            Changed = changed, Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()[..Math.Min(reason.Trim().Length, 1000)],
        });
        await db.SaveChangesAsync();

        var outcome = await planning.PlanAsync(ownerId, t.Today);
        var text = t.T("moved", item.Title, Placement(t, outcome, item.Id)) + (past ? t.T("movedPast") : "");
        return text + " " + MovesText(c, outcome.Inputs, outcome.Plan.Report.Moves, item.Id, ownerId) + UndoText(t, await changes.CompleteAsync(change, c.Me));
    }

    /// <summary>Offered only when other work moved: "Say undo to put it all back", or, for a task that moved on, only what it had pushed.</summary>
    private static string UndoText(McpText t, UndoDto undo) =>
        (undo.Moved > 0 ? " " + t.T("undoOffer") : "") + (undo.PushedEarlier > 0 ? " " + t.T("undoPushedOffer", undo.PushedEarlier) : "");

    /// <summary>Puts back the caller's latest change to a plan (or the latest one to a task), or only the other work it pushed aside.</summary>
    public async Task<string> UndoAsync(McpContext c, string? task, string what)
    {
        var t = c.Text;
        var onlyPushed = what.Trim().ToLowerInvariant() switch
        {
            "everything" or "" => false,
            "pushed_work" => true,
            _ => throw new McpException(t.T("badUndo")),
        };
        var item = string.IsNullOrWhiteSpace(task) ? null : await FindTaskAsync(c, task);
        var change = await changes.FindAsync(c.Me, item?.Id, onlyPushed) ?? throw new McpException(t.T("nothingToUndo"));
        var (status, result) = await changes.UndoAsync(c.Me, change.Id, onlyPushed);
        if (status == UndoStatus.Given)
        {
            throw new McpException(t.T("undoGiven"));
        }

        if (result is null)
        {
            throw new McpException(t.T("nothingToUndo"));
        }

        string Name(UndoLeftDto l) => l.Title is { } title ? $"\"{title}\"" : l.Recurring ? t.T("someRecurring") : t.T("busy");
        var subject = result.Title is { } s ? $"\"{s}\"" : t.T("someRecurring");
        var lines = new List<string>();
        if (result.Dropped)
        {
            lines.Add(t.T("undoDropped", subject));
        }
        else if (result.SubjectBack)
        {
            lines.Add(t.T("undoMoved", subject));
        }

        if (result.PutBack > 0)
        {
            lines.Add(t.T(result.PutBack == 1 ? "undoBackOne" : "undoBack", result.PutBack));
        }

        lines.AddRange(result.Left.Take(8).Select(l => t.T(l.Why switch
        {
            UndoLeft.MovedByHand => "undoByHand",
            UndoLeft.Started => "undoStarted",
            UndoLeft.Passed => "undoPassed",
            _ => "undoTaken",
        }, Name(l))));
        return lines.Count == 0 ? t.T("undoAlready") : string.Join(" ", lines);
    }

    /// <summary>Whether one of the person's own all-day events blocks the day: yes, no, or calendar (only their own time off blocks).</summary>
    public async Task<string> AllDayBlocksAsync(McpContext c, string name, string? date, string blocks)
    {
        var t = c.Text;
        bool? value = blocks.Trim().ToLowerInvariant() switch
        {
            "yes" or "true" or "blocks" => true,
            "no" or "false" => false,
            "calendar" or "default" or "reset" => null,
            _ => throw new McpException(t.T("badBlocks")),
        };

        var zone = await ZoneOfAsync(c.Me.Id) ?? t.Zone;
        var day = ParseDay(c, date);
        var from = Kept.Core.Scheduling.PlanningCalendar.At(day ?? t.Today, TimeOnly.MinValue, zone);
        var until = day is { } d ? Kept.Core.Scheduling.PlanningCalendar.At(d.AddDays(1), TimeOnly.MinValue, zone) : DateTimeOffset.MaxValue;
        var query = db.CalendarEvents.Where(e => e.UserId == c.Me.Id && e.AllDay && e.End > from && e.Start < until);
        foreach (var word in SearchText.Words(name ?? "").Take(8))
        {
            var pattern = "%" + word.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(e => EF.Functions.ILike(e.Title, pattern));
        }

        var found = await query.OrderBy(e => e.Start).Take(6).ToListAsync();
        string When(CalendarEvent e) => t.Day(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(e.Start, zone).DateTime));
        var e = found.Count switch
        {
            0 => throw new McpException(t.T("noAllDay", name ?? "")),
            _ when found.Count == 1 || day is null => found[0],
            _ => throw new McpException(t.T("ambiguousAllDay", name ?? "", string.Join("; ", found.Select(x => $"{x.Title} ({When(x)})")))),
        };

        e.Blocks = value;
        e.Classify();
        await db.SaveChangesAsync();
        var state = t.T(e.Kind.IsOff() ? "blocksDay" : "doesntBlock");
        return t.T("allDaySet", e.Title, When(e), value is null ? t.T("followsCalendar", state) : state);
    }

    public async Task<string> SetStatusAsync(McpContext c, string task, string status, string? reason)
    {
        var t = c.Text;
        var item = await FindTaskAsync(c, task, includeDone: true);
        if (!c.Me.CanEdit(item))
        {
            throw new McpException(t.T("notAllowed"));
        }

        var why = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()[..Math.Min(reason.Trim().Length, 1000)];
        var (next, kind) = status.ToLowerInvariant().Replace(' ', '_').Replace('-', '_') switch
        {
            "done" => (WorkStatus.Done, PlanEventKind.Completed),
            "not_done" or "notdone" or "missed" => (WorkStatus.Open, PlanEventKind.Missed),
            "dropped" or "drop" => (WorkStatus.Dropped, PlanEventKind.Dropped),
            "open" or "reopen" => (WorkStatus.Open, PlanEventKind.Reopened),
            _ => throw new McpException("Use done, not_done, dropped or open."),
        };
        // Agents worked on it: an agent's part being finished is not the task being done. Only the person says so, in Kept.
        if (next == WorkStatus.Done && await Agents.AgentSessionService.HasSessionsAsync(db, item.Id))
        {
            throw new McpException(t.T("doneByPerson", item.Title));
        }

        item.Status = next;
        item.CompletedAt = next == WorkStatus.Done ? clock.GetUtcNow() : null;
        item.WaitingUntil = null;
        item.UpdatedAt = clock.GetUtcNow();
        db.PlanEvents.Add(new PlanEvent { OrgId = c.Me.OrgId, WorkItemId = item.Id, ActorId = c.Me.Id, Kind = kind, Reason = why });
        await db.SaveChangesAsync();

        var ownerId = item.OwnerId ?? c.Me.Id;
        var outcome = await planning.PlanAsync(ownerId, t.Today);
        return kind switch
        {
            PlanEventKind.Completed => t.T("done", item.Title),
            PlanEventKind.Dropped => t.T("dropped", item.Title),
            PlanEventKind.Missed => t.T("notDone", item.Title, Placement(t, outcome, item.Id)),
            _ => t.T("reopened", item.Title, Placement(t, outcome, item.Id)),
        };
    }

    public async Task<string> MissionsAsync(McpContext c)
    {
        var t = c.Text;
        var missions = await db.WorkItems.AsNoTracking().Where(w => w.OwnerId == null && w.Status == WorkStatus.Open)
            .OrderBy(w => w.DeadlineAt == null).ThenBy(w => w.DeadlineAt).ThenByDescending(w => w.Rank).Take(10).ToListAsync();
        if (missions.Count == 0)
        {
            return t.T("noMissions");
        }

        return t.T("missions", t.Tasks(missions.Count), string.Join("; ", missions.Select(m =>
            t.T("mission", m.Title, t.Duration(m.EffectiveEffortSeconds / 60), (m.DeadlineAt ?? m.TargetAt) is { } due ? t.T("due", t.When(due)) : ""))));
    }

    public async Task<string> ClaimAsync(McpContext c, string task)
    {
        var t = c.Text;
        var item = await FindTaskAsync(c, task);
        if (item.OwnerId is not null)
        {
            throw new McpException(t.T("notMission", item.Title));
        }

        // The shared rule (Needs attention, the tasks API, here): room in the window first, then first claim wins, then a replan.
        var result = await MissionClaim.ClaimAsync(db, planning, c.Me, item.Id, clock, CancellationToken.None);
        switch (result.Outcome)
        {
            case ClaimOutcome.NotFound:
            case ClaimOutcome.Taken when item.OwnerId is null && item.Status != WorkStatus.Open:
                throw new McpException(t.T("notMission", item.Title));
            case ClaimOutcome.Taken:
                throw new McpException(t.T("claimedFirst", item.Title));
            case ClaimOutcome.NoRoom:
                var window = item.DeadlineAt ?? item.TargetAt;
                throw new McpException(t.T("noRoomToClaim", item.Title, window is { } w ? t.T("fitsBefore", t.When(w)) : "", t.Duration(result.Fit?.MissingMinutes ?? 0)));
        }

        var now = clock.GetUtcNow();
        var blocks = await db.ScheduledBlocks.AsNoTracking().Where(b => b.WorkItemId == item.Id && b.UserId == c.Me.Id && b.End > now).OrderBy(b => b.Start).ToListAsync();
        var placement = blocks.Count == 0 ? t.T("notPlannedYet") : t.List(blocks.Select(b => t.Span(b.Start, b.End)));
        return t.T("claimed", item.Title, placement) + " " + ClaimMovesText(t, result.Fit);
    }

    // ---------- Tasks waiting for your reply ----------

    /// <summary>What someone gave the person that still waits for their reply; reading it here counts as seen.</summary>
    public async Task<string> WaitingAsync(McpContext c)
    {
        var t = c.Text;
        var now = clock.GetUtcNow();
        var waiting = await AttentionItems.ToAccept(db, c.Me).AsNoTracking().OrderBy(i => i.CreatedAt).Take(10)
            .Select(i => new { i.Id, i.Title, Due = i.DeadlineAt ?? i.TargetAt, From = db.Users.Where(u => u.Id == i.CreatedById).Select(u => u.DisplayName).FirstOrDefault() })
            .ToListAsync();
        // Work they gave someone that can't be done in time waits for them too.
        var doesntFit = await misses.ListAsync(c.Me, CancellationToken.None);
        var choices = doesntFit.Count == 0 ? "" : string.Join(" ", doesntFit.Take(10).Select(m => DoesntFitText(t, m))) + " " + t.T("fitHow");
        if (waiting.Count == 0)
        {
            return choices.Length > 0 ? choices : t.T("noneWaiting");
        }

        var lines = new List<string>();
        foreach (var w in waiting)
        {
            await acceptance.SeenAsync(c.Me, w.Id, "chat", CancellationToken.None);
            var planned = await acceptance.PlannedEndAsync(c.Me.Id, w.Id, now, CancellationToken.None);
            lines.Add(t.T("waitingItem", w.Title, w.From is { } from ? t.T("waitingFrom", from) : "", w.Due is { } due ? t.T("due", t.When(due)) : "",
                planned is { } end ? t.T("waitingPlanned", t.When(end)) : t.T("waitingUnplanned")));
        }

        return t.T("waiting", t.Tasks(waiting.Count), string.Join("; ", lines)) + " " + t.T("waitingHow") + (choices.Length > 0 ? " " + choices : "");
    }

    /// <summary>The person's reply to a task given to them: accept (by the time Kept planned), pick a time, or can't by then with a reason.</summary>
    public async Task<string> ReplyAsync(McpContext c, string task, string reply, string? when, string? reason, string? person = null)
    {
        FrameMissAnswer? given = reply?.Trim().ToLowerInvariant() switch
        {
            "plan_then" => FrameMissAnswer.PlanThen,
            "pick_date" => FrameMissAnswer.PickDate,
            "give_to" => FrameMissAnswer.GiveTo,
            _ => null,
        };
        if (given is { } answer)
        {
            return await AnswerDoesntFitAsync(c, task, answer, when, person);
        }

        var t = c.Text;
        var item = await FindTaskAsync(c, task);
        if (!await AttentionItems.ToAccept(db, c.Me).AnyAsync(i => i.Id == item.Id))
        {
            throw new McpException(t.T("notWaiting", item.Title));
        }

        var now = clock.GetUtcNow();
        switch (reply?.Trim().ToLowerInvariant())
        {
            case "accept":
            {
                var end = await acceptance.PlannedEndAsync(c.Me.Id, item.Id, now, CancellationToken.None) ?? throw new McpException(t.T("acceptNeedsTime", item.Title));
                var accepted = await acceptance.CommitAsync(c.Me, item.Id, end, null, AcceptanceReply.Accepted, CancellationToken.None);
                return accepted.Ok ? t.T("accepted", item.Title, t.When(accepted.Value!.DueAt)) : throw new McpException(t.T("replyFailed", item.Title));
            }

            case "pick_time":
            {
                var at = ParseInstant(c, when, c.Me.TimeZone, dateMeansStart: true) ?? throw new McpException(t.T("pickNeedsTime"));
                var picked = await acceptance.CommitAsync(c.Me, item.Id, at, null, AcceptanceReply.PickedTime, CancellationToken.None, start: at);
                return picked.Status switch
                {
                    TaskActionStatus.Ok => t.T("accepted", item.Title, t.When(picked.Value!.DueAt)),
                    TaskActionStatus.Invalid => throw new McpException(t.T("pickNeedsTime")),
                    _ => throw new McpException(t.T("replyFailed", item.Title)),
                };
            }

            case "cant_by_then":
            {
                var giver = await db.Users.AsNoTracking().Where(u => u.Id == item.CreatedById).Select(u => u.DisplayName).SingleOrDefaultAsync();
                var cant = await acceptance.CantByThenAsync(c.Me, item.Id, reason, CancellationToken.None);
                return cant.Status switch
                {
                    TaskActionStatus.Ok => t.T("cantByThen", item.Title, giver ?? ""),
                    TaskActionStatus.Invalid => throw new McpException(t.T("cantNeedsReason")),
                    _ => throw new McpException(t.T("replyFailed", item.Title)),
                };
            }

            default:
                throw new McpException(t.T("badReply"));
        }
    }

    /// <summary>What the claim moved in the claimer's own plan (all theirs, so titles are shown).</summary>
    private static string ClaimMovesText(McpText t, FitSummaryDto? fit)
    {
        var lines = (fit?.Moves ?? []).Take(8).Select(m =>
        {
            var title = m.Title is { } x ? $"\"{x}\"" : t.T("someRecurring");
            return m.Kind switch
            {
                MoveKind.Unscheduled => t.T("unscheduled", title),
                MoveKind.Shrunk => t.T("shrunk", title),
                _ => t.T("moves", title, m.After.Count > 0 ? t.When(m.After[0].Start) : t.T("notPlannedYet")),
            };
        }).ToList();
        return lines.Count == 0 ? t.T("nothingMoves") : string.Join(" ", lines);
    }

    private static string Placement(McpText t, PlanOutcome outcome, Guid taskId)
    {
        var blocks = outcome.Plan.Blocks.Where(b => b.TaskId == taskId && b.End > t.Now).OrderBy(b => b.Start).ToList();
        return blocks.Count == 0 ? t.T("notPlannedYet") : t.List(blocks.Select(b => t.Span(b.Start, b.End)));
    }

    // ---------- Search, recap, explain ----------

    public async Task<string> SearchAsync(McpContext c, string query, string? type)
    {
        var t = c.Text;
        Core.Search.SearchEntity? entity;
        try
        {
            entity = SearchService.ParseType(type);
        }
        catch (ArgumentException)
        {
            throw new McpException("Use type all, tasks, goals, policies, people, tickets or history.");
        }

        var result = await search.SearchAsync(c.Me, query, entity, 10);
        if (result.Hits.Count == 0)
        {
            return t.T("noResults", query);
        }

        var lines = new List<string> { t.T("results", result.Hits.Count) };
        foreach (var h in result.Hits)
        {
            var parts = new List<string> { $"{t.T("r." + h.Type)}: {h.Title}" };
            if (h.Owner is not null)
            {
                parts.Add(h.Owner);
            }

            if (h.At is { } at)
            {
                parts.Add(t.When(at));
            }

            if (h.Status is not null && h.Type is "task" or "goal" or "ticket")
            {
                parts.Add(h.Status);
            }

            if (h.Type == "history" && h.Reason is not null)
            {
                parts.Add(t.T("reasonWas", h.Reason));
            }

            if (h.External)
            {
                parts.Add(t.T("external", h.Provider));
            }

            lines.Add(string.Join(" · ", parts));
        }

        return string.Join("\n", lines);
    }

    /// <summary>
    /// The facts for a recap, for the chatbot's own model to summarise (Kept's AI isn't used when a chatbot is in the
    /// loop). Outside text is labelled external.
    /// </summary>
    public async Task<string> RecapAsync(McpContext c, string task)
    {
        var t = c.Text;
        var item = await FindTaskAsync(c, task, includeDone: true);
        var lines = new List<string> { t.T("recapIntro", item.Title, t.When(t.Now)) };
        if ((item.DeadlineAt ?? item.TargetAt) is { } due)
        {
            lines.Add(t.T("due", t.When(due)).TrimStart(',', ' '));
        }

        if (!string.IsNullOrWhiteSpace(item.Notes))
        {
            lines.Add($"Notes: {item.Notes}");
        }

        if (item.ExternalItemId is { } x && await db.ExternalItems.AsNoTracking().FirstOrDefaultAsync(i => i.Id == x) is { } ext)
        {
            lines.Add($"[{t.T("external", ext.Provider)}] {ext.ExternalId} {ext.Title} ({ext.State})");
        }

        if (item.TriggerEventId is { } tr && await db.TriggerEvents.AsNoTracking().FirstOrDefaultAsync(e => e.Id == tr) is { } trigger)
        {
            lines.Add($"[{t.T("external", trigger.Source.ToString().ToLowerInvariant())}] {trigger.Summary} ({t.When(trigger.OccurredAt)})");
        }

        var commitments = await db.Commitments.AsNoTracking().Where(k => k.WorkItemId == item.Id).OrderBy(k => k.CreatedAt).ToListAsync();
        lines.AddRange(commitments.Select(k => $"Commitment ({k.State.ToString().ToLowerInvariant()}): {t.Duration(k.EstimateSeconds / 60)} by {t.When(k.DueAt)}"));
        lines.Add(await ExplainAsync(c, item.Id.ToString()));
        return string.Join("\n", lines);
    }

    public async Task<string> ExplainAsync(McpContext c, string task)
    {
        var t = c.Text;
        var item = await FindTaskAsync(c, task, includeDone: true);
        var events = await db.PlanEvents.AsNoTracking().Where(e => e.WorkItemId == item.Id).OrderByDescending(e => e.At).Take(6).ToListAsync();
        if (events.Count == 0)
        {
            return t.T("explainNone", item.Title);
        }

        return t.T("explain", item.Title, string.Join(" ", events.OrderBy(e => e.At).Select(e =>
            $"{t.When(e.At)}: {e.Kind.ToString().ToLowerInvariant()}{(e.Reason is null ? "" : $", {e.Reason.TrimEnd('.')}")}.")));
    }

    // ---------- Helpers ----------

    private int Effort(McpContext c, int minutes) =>
        minutes is >= 1 and <= WorkItem.MaxEffortSeconds / 60 ? minutes : throw new McpException(c.Text.T("badEffort"));

    private async Task<TimeZoneInfo?> ZoneOfAsync(Guid userId)
    {
        var id = await db.Users.Where(u => u.Id == userId).Select(u => u.TimeZone).FirstOrDefaultAsync();
        return id is not null && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : null;
    }

    /// <summary>Yourself, or (managers) someone in your org by email or name.</summary>
    internal async Task<(Guid Id, string Name)> OwnerAsync(McpContext c, string? person)
    {
        if (string.IsNullOrWhiteSpace(person) || person is "me" or "myself")
        {
            return (c.Me.Id, c.User.DisplayName);
        }

        var p = person.Trim();
        var matches = await db.Users.Where(u => u.OrgId == c.Me.OrgId && (u.Email == p || u.DisplayName == p
                || EF.Functions.ILike(u.DisplayName, p + "%") || EF.Functions.ILike(u.Email!, p + "@%")))
            .Select(u => new { u.Id, u.DisplayName }).Take(3).ToListAsync();
        if (matches.Count != 1)
        {
            throw new McpException(c.Text.T("noPerson", p));
        }

        if (matches[0].Id != c.Me.Id && !c.Me.IsManager)
        {
            throw new McpException(c.Text.T("managersOnly"));
        }

        return (matches[0].Id, matches[0].DisplayName);
    }

    /// <summary>A task by id or by words of its title, among the tasks the caller may see.</summary>
    internal async Task<WorkItem> FindTaskAsync(McpContext c, string task, bool includeDone = false)
    {
        var t = c.Text;
        var me = c.Me;
        if (Guid.TryParse(task, out var id))
        {
            return await me.FindVisibleTaskAsync(db, id) ?? throw new McpException(t.T("notFound", task));
        }

        var words = SearchText.Words(task ?? "").Take(8).ToList();
        if (words.Count == 0)
        {
            throw new McpException(t.T("notFound", task));
        }

        var query = db.WorkItems.Where(TaskAccess.Visible(me));
        if (!includeDone)
        {
            query = query.Where(i => i.Status == WorkStatus.Open);
        }

        foreach (var word in words)
        {
            var pattern = "%" + word.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(i => EF.Functions.ILike(i.Title, pattern));
        }

        // Your own first, then unassigned, then the rest (managers).
        var found = await query.OrderBy(i => i.OwnerId == me.Id ? 0 : i.OwnerId == null ? 1 : 2).ThenByDescending(i => i.UpdatedAt).Take(6).ToListAsync();
        var exact = found.Where(i => string.Equals(i.Title, task!.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList();
        if (exact.Count == 1)
        {
            return exact[0];
        }

        var mine = found.Where(i => i.OwnerId == me.Id).ToList();
        return found.Count switch
        {
            0 => throw new McpException(t.T("notFound", task)),
            1 => found[0],
            _ when mine.Count == 1 => mine[0],
            _ => throw new McpException(t.T("ambiguous", task, t.List(found.Take(5).Select(i => $"\"{i.Title}\"")))),
        };
    }

    private DateOnly? ParseDay(McpContext c, string? date)
    {
        if (string.IsNullOrWhiteSpace(date) || date is "today")
        {
            return null;
        }

        if (date is "tomorrow")
        {
            return c.Text.Today.AddDays(1);
        }

        return DateOnly.TryParse(date, CultureInfo.InvariantCulture, out var d) ? d : throw new McpException(c.Text.T("badDate", date));
    }

    private static Horizon ParseHorizon(string? horizon) => horizon?.ToLowerInvariant().Replace("_", "").Replace(" ", "") switch
    {
        "today" => Horizon.Today,
        "whenthereisroom" or "whenroom" or "later" or "someday" => Horizon.WhenThereIsRoom,
        _ => Horizon.ThisWeek,
    };

    /// <summary>
    /// An ISO date-time with an offset, or a local date-time or date in the person's time zone. A bare date means the end
    /// of that day's work (17:00), or its start when moving work to that day.
    /// </summary>
    private DateTimeOffset? ParseInstant(McpContext c, string? value, TimeZoneInfo zone, bool dateMeansStart = false)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var v = value.Trim();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);
        if (v is "today" or "tomorrow")
        {
            var day = v == "today" ? today : today.AddDays(1);
            return Kept.Core.Scheduling.PlanningCalendar.At(day, dateMeansStart ? new TimeOnly(0, 0) : new TimeOnly(17, 0), zone);
        }

        if (DateOnly.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return Kept.Core.Scheduling.PlanningCalendar.At(date, dateMeansStart ? new TimeOnly(0, 0) : new TimeOnly(17, 0), zone);
        }

        var hasOffset = v.EndsWith('Z') || System.Text.RegularExpressions.Regex.IsMatch(v, @"[+-]\d\d:?\d\d$");
        if (hasOffset && DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant))
        {
            return instant.ToUniversalTime();
        }

        if (DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            return Kept.Core.Scheduling.PlanningCalendar.At(DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local), zone);
        }

        throw new McpException(c.Text.T("badDate", value));
    }
}
