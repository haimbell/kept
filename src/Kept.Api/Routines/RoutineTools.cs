using System.ComponentModel;
using System.Globalization;
using Kept.Api.Mcp;
using Kept.Api.Search;
using Kept.Api.Teams;
using Kept.Core.Planning;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Kept.Api.Routines;

/// <summary>
/// The routine tools: managers mostly set routines up by talking to their chatbot, so these are the main way in. Same
/// rules as the web app (<see cref="RoutineService"/>): yourself or the people you manage, changed by whoever set it
/// up, the person's managers or an admin, accepted once by the person it is for. Answers say what was set up, when the first task appears and is due,
/// and who still has to accept it.
/// </summary>
[McpServerToolType]
public static class RoutineTools
{
    private static Task<string> Run(IServiceProvider services, string tool, string scope, bool write, Func<RoutineAgent, McpContext, Task<string>> work)
    {
        var agent = services.GetRequiredService<RoutineAgent>();
        return services.GetRequiredService<McpCaller>().RunAsync(tool, scope, write, c => work(agent, c));
    }

    [McpServerTool(Name = "add_routine", Title = "Add a routine", Destructive = false)]
    [Description("Sets up a routine: work that comes back every month or every week and is due on a set day, such as \"issue invoices to all clients by the 3rd of each month\" or \"send the pipeline report every Friday\". Each cycle Kept creates one task with that deadline and effort a few days before the due day, and plans it. Managers may set one up for someone they manage (person); that person accepts it once, then every cycle's task goes straight into their plan. For one-off work use add_task.")]
    public static Task<string> AddRoutine(IServiceProvider services,
        [Description("What to do each time, in the person's words (\"Issue invoices to all clients\").")] string title,
        [Description("When each cycle is due: a day of the month for a monthly routine (1–31, \"3rd\", or \"last\"; days past a short month's end fall on its last day), or a weekday for a weekly one (\"friday\"). A due day the person doesn't work moves to their next working day.")] string due_day,
        [Description("Effort for each cycle, in minutes.")] int effort_minutes,
        [Description("\"monthly\" or \"weekly\". Left out, a day number means monthly and a weekday weekly.")] string? cadence = null,
        [Description("How many days before the due day each cycle's task appears: 0–27 monthly (default 3), 0–6 weekly (default 1).")] int? lead_days = null,
        [Description("Notes for each cycle's task.")] string? notes = null,
        [Description("Managers: the person's email or name, someone you manage. Defaults to yourself.")] string? person = null) =>
        Run(services, "add_routine", McpCaller.WriteScope, true, (a, c) => a.AddAsync(c, title, due_day, effort_minutes, cadence, lead_days, notes, person));

    [McpServerTool(Name = "list_routines", Title = "Routines", ReadOnly = true)]
    [Description("The person's routines (monthly or weekly work with a due day): each one's due day, effort, whether it waits to be accepted or is paused, when it is next due and how the latest cycles went (done, late, overdue). Managers may ask for someone they manage.")]
    public static Task<string> ListRoutines(IServiceProvider services,
        [Description("Managers: the person's email or name. Defaults to yourself.")] string? person = null) =>
        Run(services, "list_routines", McpCaller.ReadScope, false, (a, c) => a.ListAsync(c, person));

    [McpServerTool(Name = "update_routine", Title = "Change, pause or stop a routine")]
    [Description("Changes a routine: pause it, resume it, stop it, or edit its title, due day, lead days, effort or notes. Changes apply from the current cycle on. Whoever set it up, the person's managers and admins can change it; a routine your manager gave you can't be changed or stopped by you.")]
    public static Task<string> UpdateRoutine(IServiceProvider services,
        [Description("The routine: its id, or words from its title.")] string routine,
        [Description("Optional: \"paused\", \"active\" (resume) or \"stopped\".")] string? status = null,
        [Description("New title.")] string? title = null,
        [Description("New due day: a day of the month (1–31 or \"last\") or a weekday.")] string? due_day = null,
        [Description("\"monthly\" or \"weekly\", when the cadence changes.")] string? cadence = null,
        [Description("New lead days.")] int? lead_days = null,
        [Description("New effort for each cycle, in minutes.")] int? effort_minutes = null,
        [Description("New notes.")] string? notes = null) =>
        Run(services, "update_routine", McpCaller.WriteScope, true, (a, c) => a.UpdateAsync(c, routine, status, title, due_day, cadence, lead_days, effort_minutes, notes));

    [McpServerTool(Name = "accept_routine", Title = "Accept a routine")]
    [Description("Answers a routine your manager gave you, once: accept it (optionally with your own estimate for each cycle) and every cycle's task goes straight into your plan; or decline it back to them.")]
    public static Task<string> AcceptRoutine(IServiceProvider services,
        [Description("The routine: its id, or words from its title.")] string routine,
        [Description("\"accept\" (default) or \"decline\".")] string? answer = null,
        [Description("Your own estimate for each cycle, in minutes.")] int? estimate_minutes = null) =>
        Run(services, "accept_routine", McpCaller.WriteScope, true, (a, c) => a.AcceptAsync(c, routine, answer, estimate_minutes));
}

/// <summary>What the routine tools do, on <see cref="RoutineService"/>.</summary>
public sealed class RoutineAgent(KeptDbContext db, RoutineService routines, AgentService agent)
{
    public async Task<string> AddAsync(McpContext c, string title, string dueDay, int effortMinutes, string? cadence, int? leadDays, string? notes, string? person)
    {
        var t = c.Text;
        var (ownerId, ownerName) = await agent.OwnerAsync(c, person);
        if (!await routines.CanSetUpForAsync(c.Me, ownerId, default))
        {
            throw new McpException(t.T("notYourReport"));
        }

        var (kind, day, weekday) = ParseDue(t, dueDay, cadence);
        var fields = new RoutineFields(title ?? "", kind, day, weekday, leadDays ?? RoutineService.DefaultLeadDays(kind), effortMinutes, notes);
        Check(t, fields);

        var routine = await routines.CreateAsync(c.Me, ownerId, fields, default);
        var dto = (await routines.DtosAsync(c.Me, [routine], default))[0];
        var lines = new List<string>
        {
            ownerId == c.Me.Id
                ? t.T("routineAdded", routine.Title, Cadence(t, routine), t.Duration(routine.EffortMinutes))
                : t.T("routineAddedFor", routine.Title, ownerName, Cadence(t, routine), t.Duration(routine.EffortMinutes)),
            Lead(t, routine.LeadDays),
        };

        if (routine.FromSomeoneElse)
        {
            // Already inside its window: the task appears as soon as they accept.
            var appears = dto.NextAppears!.Value < t.Today ? t.Today : dto.NextAppears.Value;
            lines.Add(t.T("routineMustAccept", ownerName, Day(t, appears), Day(t, dto.NextDue!.Value)));
        }
        else if (dto.Cycles.FirstOrDefault(x => x.Outcome == CycleOutcome.Open) is { } now)
        {
            lines.Add(await PlacedAsync(t, now) is { } placed ? t.T("routineFirstNow", t.When(now.DeadlineAt), placed) : t.T("routineFirstNowNoRoom", t.When(now.DeadlineAt)));
        }
        else
        {
            lines.Add(t.T("routineFirstLater", Day(t, dto.NextAppears!.Value), Day(t, dto.NextDue!.Value)));
        }

        return string.Join(" ", lines);
    }

    public async Task<string> ListAsync(McpContext c, string? person)
    {
        var t = c.Text;
        var (ownerId, ownerName) = await agent.OwnerAsync(c, person);
        if (ownerId != c.Me.Id && !await c.Me.CanSeePersonAsync(db, ownerId))
        {
            throw new McpException(t.T("notYourReport"));
        }

        var list = await db.Routines.AsNoTracking().Where(r => r.OwnerId == ownerId && r.State != RoutineState.Stopped)
            .Where(r => ownerId != c.Me.Id || r.State != RoutineState.Declined).OrderBy(r => r.CreatedAt).Take(30).ToListAsync();
        if (list.Count == 0)
        {
            return ownerId == c.Me.Id ? t.T("noRoutines") : t.T("noRoutinesFor", ownerName);
        }

        var dtos = await routines.DtosAsync(c.Me, list, default);
        var lines = new List<string> { t.T("routinesHeader", list.Count == 1 ? t.T("routines1") : t.T("routinesN", list.Count)) };
        foreach (var (r, d) in list.Zip(dtos))
        {
            var line = t.T("routineLine", r.Title, Cadence(t, r), t.Duration(r.OwnerEffortMinutes ?? r.EffortMinutes));
            if (d.From is { } from && ownerId == c.Me.Id)
            {
                line += t.T("routineFrom", from);
            }

            var parts = new List<string> { line + "." };
            parts.Add(r.State switch
            {
                RoutineState.Proposed => ownerId == c.Me.Id ? t.T("routineWaitingYou") : t.T("routineWaiting", ownerName),
                RoutineState.Paused => t.T("routineIsPaused"),
                RoutineState.Declined => t.T("routineIsDeclined", ownerName),
                _ => "",
            });
            if (d.NextDue is { } next && r.State != RoutineState.Declined)
            {
                parts.Add(t.T("routineNext", Day(t, next)));
            }

            if (d.Cycles.FirstOrDefault() is { } last)
            {
                parts.Add(t.T($"cycle.{Camel(last.Outcome.ToString())}", Day(t, last.Due)));
            }

            lines.Add(string.Join(" ", parts.Where(p => p.Length > 0)));
        }

        return string.Join("\n", lines);
    }

    public async Task<string> UpdateAsync(McpContext c, string routine, string? status, string? title, string? dueDay, string? cadence, int? leadDays, int? effortMinutes, string? notes)
    {
        var t = c.Text;
        var r = await FindAsync(c, routine);
        if (!await routines.CanChangeAsync(c.Me, r, default))
        {
            var creator = await db.Users.Where(u => u.Id == r.CreatedById).Select(u => u.DisplayName).FirstOrDefaultAsync();
            throw new McpException(creator is null || r.OwnerId != c.Me.Id ? t.T("routineNotYoursSelf", r.Title) : t.T("routineNotYours", creator, r.Title));
        }

        var editing = title is not null || dueDay is not null || cadence is not null || leadDays is not null || effortMinutes is not null || notes is not null;
        RoutineState? next = status?.Trim().ToLowerInvariant() switch
        {
            null or "" => null,
            "paused" or "pause" => RoutineState.Paused,
            "active" or "resume" or "resumed" or "running" => RoutineState.Active,
            "stopped" or "stop" or "deleted" or "delete" => RoutineState.Stopped,
            _ => throw new McpException(t.T("routineNothingToChange")),
        };
        if (next is null && !editing)
        {
            throw new McpException(t.T("routineNothingToChange"));
        }

        var answers = new List<string>();
        if (editing && r.State != RoutineState.Stopped)
        {
            var kind = r.Cadence;
            int? day = r.DayOfMonth;
            DayOfWeek? weekday = r.Weekday;
            if (dueDay is not null || cadence is not null)
            {
                (kind, day, weekday) = ParseDue(t, dueDay ?? (r.Cadence == Core.Planning.Cadence.Monthly ? r.DayOfMonth?.ToString(CultureInfo.InvariantCulture) : r.Weekday?.ToString()) ?? "", cadence);
            }

            var fields = new RoutineFields(title ?? r.Title, kind, day, weekday,
                leadDays ?? (kind == r.Cadence ? r.LeadDays : RoutineService.DefaultLeadDays(kind)), effortMinutes ?? r.EffortMinutes, notes ?? r.Notes);
            Check(t, fields);
            await routines.UpdateAsync(r, fields, default);
            var dto = (await routines.DtosAsync(c.Me, [r], default))[0];
            answers.Add(t.T("routineUpdated", r.Title, Cadence(t, r), t.Duration(r.EffortMinutes), dto.NextDue is { } d ? Day(t, d) : "–"));
        }

        if (next is { } state)
        {
            var before = r.State;
            if (!await routines.SetStateAsync(r, state, default))
            {
                throw new McpException(t.T("routineCantState", r.Title, t.T($"state.{Camel(before.ToString())}"), t.T($"to.{Camel(state.ToString())}")));
            }

            var dto = (await routines.DtosAsync(c.Me, [r], default))[0];
            answers.Add(state switch
            {
                RoutineState.Paused => t.T("routinePaused", r.Title),
                RoutineState.Stopped => t.T("routineStopped", r.Title),
                _ => t.T("routineResumed", r.Title, dto.NextDue is { } d ? Day(t, d) : "–"),
            });
        }

        return string.Join(" ", answers);
    }

    public async Task<string> AcceptAsync(McpContext c, string routine, string? answer, int? estimateMinutes)
    {
        var t = c.Text;
        var r = await FindAsync(c, routine, onlyMine: true);
        if (r.State != RoutineState.Proposed)
        {
            throw new McpException(t.T("routineNotWaiting", r.Title));
        }

        var creator = await db.Users.Where(u => u.Id == r.CreatedById).Select(u => u.DisplayName).FirstAsync();
        if (answer?.Trim().ToLowerInvariant() is "decline" or "declined" or "no")
        {
            await routines.DeclineAsync(r, default);
            return t.T("routineDeclined", r.Title, creator);
        }

        if (estimateMinutes is < 1 or > WorkItem.MaxEffortSeconds / 60)
        {
            throw new McpException(t.T("badEffort"));
        }

        await routines.AcceptAsync(r, estimateMinutes, default);
        var dto = (await routines.DtosAsync(c.Me, [r], default))[0];
        var text = t.T("routineAccepted", r.Title, dto.NextDue is { } d ? Day(t, d) : "–");
        if (dto.Cycles.FirstOrDefault(x => x.Outcome == CycleOutcome.Open) is { } open && await PlacedAsync(t, open) is { } placed)
        {
            text += t.T("routineAcceptedNow", placed);
        }

        return text;
    }

    /// <summary>A routine by id or words of its title, among those the caller may see; their own first.</summary>
    private async Task<Routine> FindAsync(McpContext c, string routine, bool onlyMine = false)
    {
        var t = c.Text;
        var query = routines.Visible(c.Me).Where(r => r.State != RoutineState.Stopped);
        if (onlyMine)
        {
            query = query.Where(r => r.OwnerId == c.Me.Id);
        }

        if (Guid.TryParse(routine, out var id))
        {
            return await query.SingleOrDefaultAsync(r => r.Id == id) ?? throw new McpException(t.T("routineNotFound", routine));
        }

        var words = SearchText.Words(routine ?? "").Take(8).ToList();
        if (words.Count == 0)
        {
            throw new McpException(t.T("routineNotFound", routine));
        }

        foreach (var word in words)
        {
            var pattern = "%" + word.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(r => EF.Functions.ILike(r.Title, pattern));
        }

        var me = c.Me.Id;
        var found = await query.OrderBy(r => r.OwnerId == me ? 0 : r.CreatedById == me ? 1 : 2).ThenByDescending(r => r.UpdatedAt).Take(6).ToListAsync();
        var exact = found.Where(r => string.Equals(r.Title, routine!.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList();
        return exact.Count == 1 ? exact[0] : found.Count switch
        {
            0 => throw new McpException(t.T("routineNotFound", routine)),
            1 => found[0],
            _ => throw new McpException(t.T("routineAmbiguous", routine, t.List(found.Take(5).Select(r => $"\"{r.Title}\"")))),
        };
    }

    /// <summary>"3", "3rd", "last" or a weekday (English or Hebrew), with the cadence when given; a number means monthly, a weekday weekly.</summary>
    internal static (Cadence Cadence, int? DayOfMonth, DayOfWeek? Weekday) ParseDue(McpText t, string dueDay, string? cadence)
    {
        var kind = cadence?.Trim().ToLowerInvariant() switch
        {
            null or "" => (Cadence?)null,
            "monthly" or "month" or "every month" => Core.Planning.Cadence.Monthly,
            "weekly" or "week" or "every week" => Core.Planning.Cadence.Weekly,
            _ => throw new McpException(t.T("routineBadDay")),
        };
        var v = (dueDay ?? "").Trim().ToLowerInvariant();
        var digits = new string([.. v.TakeWhile(char.IsDigit)]);
        if (v is "last" or "end" or "last day" or "אחרון")
        {
            digits = "31";
        }

        if (digits.Length > 0 && int.TryParse(digits, CultureInfo.InvariantCulture, out var day) && day is >= 1 and <= 31 && kind is null or Core.Planning.Cadence.Monthly)
        {
            return (Core.Planning.Cadence.Monthly, day, null);
        }

        if (WeekdayOf(v) is { } weekday && kind is null or Core.Planning.Cadence.Weekly)
        {
            return (Core.Planning.Cadence.Weekly, null, weekday);
        }

        throw new McpException(t.T("routineBadDay"));
    }

    private static DayOfWeek? WeekdayOf(string v)
    {
        v = v.Replace("יום ", "").Trim();
        foreach (var day in Enum.GetValues<DayOfWeek>())
        {
            var en = day.ToString().ToLowerInvariant();
            var he = CultureInfo.GetCultureInfo("he-IL").DateTimeFormat.GetDayName(day).Replace("יום ", "");
            if (v == en || (v.Length >= 3 && en.StartsWith(v, StringComparison.Ordinal)) || v == he)
            {
                return day;
            }
        }

        return null;
    }

    private static void Check(McpText t, RoutineFields fields)
    {
        var errors = RoutineService.Validate(fields);
        if (errors.Count == 0)
        {
            return;
        }

        throw new McpException(errors.Keys.First() switch
        {
            "title" or "notes" => t.T("routineBadTitle"),
            "effortMinutes" => t.T("badEffort"),
            "leadDays" => t.T("routineBadLead", fields.Cadence == Core.Planning.Cadence.Monthly ? Routine.MaxMonthlyLeadDays : Routine.MaxWeeklyLeadDays),
            _ => t.T("routineBadDay"),
        });
    }

    /// <summary>"every month by the 3rd", "every week by Friday".</summary>
    internal static string Cadence(McpText t, Routine r) => r.Cadence == Core.Planning.Cadence.Weekly
        ? t.T("weeklyBy", t.Weekday(r.Weekday!.Value))
        : t.T(r.DayOfMonth >= 29 ? "monthlyByLast" : "monthlyBy", t.Ordinal(r.DayOfMonth!.Value));

    private static string Lead(McpText t, int days) => days == 0 ? t.T("leadOnDay") : t.T("leadBefore", t.Days(days));

    private static string Day(McpText t, DateOnly date) => t.Day(date) is var d && (date.DayNumber - t.Today.DayNumber) is > 1 and < 7 ? $"{d} {date.ToString("d MMMM", t.Culture)}" : d;

    private static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    /// <summary>Where this cycle's task landed in the plan, or null when it has no time yet.</summary>
    private async Task<string?> PlacedAsync(McpText t, RoutineCycleDto cycle)
    {
        var blocks = await db.ScheduledBlocks.AsNoTracking().Where(b => b.WorkItemId == cycle.TaskId).OrderBy(b => b.Start).Take(4).ToListAsync();
        return blocks.Count == 0 ? null : t.List(blocks.Select(b => t.Span(b.Start, b.End)));
    }
}
