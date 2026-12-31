using Kept.Core.Calendar;

namespace Kept.Core.Scheduling;

/// <summary>
/// Plans a person's window of time. Deterministic and pure: the same request always gives the same plan.
/// A solver can replace it later behind this interface without touching callers.
/// </summary>
public interface IScheduler
{
    /// <summary>Builds the plan (steps 1–10 of the plan's Scheduler section) and its report.</summary>
    SchedulePlan Plan(ScheduleRequest request);

    /// <summary>Dry run: would <paramref name="candidate"/> fit, where, and what would move? Saves nothing.</summary>
    FitResult Fit(ScheduleRequest request, SchedTask candidate);
}

public sealed class RuleBasedScheduler : IScheduler
{
    public SchedulePlan Plan(ScheduleRequest request) => new Run(request).Execute();

    public FitResult Fit(ScheduleRequest request, SchedTask candidate)
    {
        // Compare against the plan as it would be without the candidate, so the moves are the candidate's doing.
        var without = Plan(request);
        var n = 0;
        var current = without.Blocks
            .Select(b => new ExistingBlock(DeterministicId(++n), b.TaskId, b.RecurringId, b.Start, b.End, b.Pinned))
            .ToList();
        var with = Plan(request with
        {
            Existing = current,
            Tasks = [.. request.Tasks.Where(t => t.Id != candidate.Id), candidate],
        });

        var placement = with.Blocks.Where(b => b.TaskId == candidate.Id).Select(b => b.At).ToList();
        var missing = with.Report.NotFitted.Where(x => x.TaskId == candidate.Id).Sum(x => x.MissingMinutes);
        var risk = with.Report.AtRisk.FirstOrDefault(x => x.TaskId == candidate.Id);
        return new FitResult
        {
            Fits = missing == 0 && risk is null,
            Placement = placement,
            MissingMinutes = missing,
            Risk = risk,
            Moves = [.. with.Report.Moves.Where(m => m.TaskId != candidate.Id)],
        };
    }

    private static Guid DeterministicId(int n)
    {
        var bytes = new byte[16];
        BitConverter.GetBytes(n).CopyTo(bytes, 0);
        return new Guid(bytes);
    }

    private enum K
    {
        Meeting,
        Off,
        Prep,
        WrapUp,
        Constant,
        Block,
        Switch,
    }

    private sealed record Item(K Kind, Interval At)
    {
        public Guid? TaskId { get; init; }
        public Guid? RecurringId { get; init; }
        public Guid? ContextId { get; init; }
        public Guid? EventId { get; init; }
        public Guid? ConstantId { get; init; }
        public bool Kept { get; init; }
        public bool Pinned { get; init; }
        public Guid? ExistingId { get; init; }
        public MeetingAudience Audience { get; init; }
        public bool FullRoom { get; init; } = true;
    }

    /// <summary>One thing to place: a task or a recurring budget.</summary>
    private sealed record Unit(Guid? TaskId, Guid? RecurringId, Guid? ContextId, int MinBlock, bool Splittable);

    private sealed class Run
    {
        private static readonly TimeSpan Lookback = TimeSpan.FromHours(4);

        private readonly ScheduleRequest _r;
        private readonly ScheduleSettings _s;
        private readonly Interval _range;
        private readonly List<Interval> _working;
        private readonly List<Item> _items = [];
        private readonly Dictionary<Guid, SchedTask> _tasks;
        private readonly Dictionary<Guid, SchedRecurring> _recurring;
        private readonly Dictionary<Guid, List<Interval>> _prevTask = [];
        private readonly Dictionary<Guid, List<Interval>> _prevRecurring = [];
        private readonly Dictionary<Guid, int> _keptAfterNowTask = [];
        private readonly Dictionary<Guid, int> _keptAfterNowRecurring = [];
        private readonly HashSet<Guid> _processed = [];
        private readonly HashSet<Guid> _inProgress = [];
        private readonly HashSet<Guid> _notFullyPlaced = [];
        private readonly List<NotFitted> _notFitted = [];
        private readonly List<AtRisk> _atRisk = [];
        private readonly List<RecurringShort> _recurringShort = [];
        private readonly List<Guid> _constantsSqueezed = [];
        private int _pendingRecurringMin;

        public Run(ScheduleRequest r)
        {
            _r = r;
            _s = r.Settings;
            var from = r.Now > r.WindowStart ? r.Now : r.WindowStart;
            var until = r.ReplanUntil is { } u && u < r.WindowEnd ? u : r.WindowEnd;
            _range = new Interval(from, until > from ? until : from);
            _working = IntervalMath.Intersect(r.WorkingTime, [new Interval(r.WindowStart, r.WindowEnd)]);
            _tasks = r.Tasks.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());
            _recurring = r.Recurring.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
        }

        public SchedulePlan Execute()
        {
            // 1. Free time: working hours minus fixed events, with prep and wrap-up kept around client meetings.
            AddEvents();
            // 2. Pinned blocks, blocks already started, and blocks outside the replan range stay where they are.
            KeepFixedBlocks();
            ReserveConstants();

            // Work the person is on right now goes first, so it carries on from now.
            foreach (var task in _tasks.Values.Where(t => t.Running).OrderBy(t => t.Id))
            {
                PlaceTask(task);
            }

            // 3. Deadline-bound work first, in deadline order.
            foreach (var task in _tasks.Values.Where(t => t.IsDeadlineBound).OrderBy(DeadlineOrder).ThenBy(t => t.Id))
            {
                PlaceTask(task);
            }

            // 4–8. The flexible rest, in horizon, rank, deadline, commitment order; recurring budgets at their rank.
            _pendingRecurringMin = _recurring.Values.Sum(RemainingMin);
            foreach (var entry in FlexibleOrder())
            {
                if (entry.Task is { } task)
                {
                    PlaceTask(task);
                }
                else if (entry.Recurring is { } recurring)
                {
                    PlaceRecurring(recurring);
                }
            }

            if (_s.GrowRecurringToMax)
            {
                foreach (var recurring in _recurring.Values.OrderBy(x => x.Horizon).ThenByDescending(x => x.Rank).ThenBy(x => x.Id))
                {
                    var placed = RecurringMinutesAfterNow(recurring.Id);
                    var more = recurring.MaxMinutes - placed;
                    if (more > 0 && !SkipInInterrupt(null, recurring.Id))
                    {
                        PlaceUnit(UnitOf(recurring), more, _range.Start, _range.End, allowPartial: true, batch: true);
                    }
                }
            }

            // 9. Whatever is left stays free. 10. Report.
            return BuildPlan();
        }

        private static (DateTimeOffset, DateTimeOffset, int, DateTimeOffset) DeadlineOrder(SchedTask t) =>
            ((t.TargetAt ?? t.DeadlineAt)!.Value, t.DeadlineAt ?? DateTimeOffset.MaxValue, -t.Rank, t.CreatedAt);

        private sealed record FlexEntry(SchedTask? Task, SchedRecurring? Recurring);

        private IEnumerable<FlexEntry> FlexibleOrder() =>
            _tasks.Values.Where(t => !t.IsDeadlineBound).Select(t => new FlexEntry(t, null))
                .Concat(_recurring.Values.Select(x => new FlexEntry(null, x)))
                .OrderBy(e => e.Task?.Horizon ?? e.Recurring!.Horizon)
                .ThenByDescending(e => e.Task?.Rank ?? e.Recurring!.Rank)
                .ThenBy(e => e.Task?.DeadlineAt ?? DateTimeOffset.MaxValue)
                .ThenBy(e => e.Task?.CommittedAt ?? DateTimeOffset.MaxValue)
                .ThenBy(e => e.Task?.CreatedAt ?? DateTimeOffset.MinValue)
                .ThenBy(e => e.Task?.Id ?? e.Recurring!.Id)
                .ToList();

        // ---- Step 1 and 2: the fixed frame ----

        private void AddEvents()
        {
            foreach (var e in _r.Events.Where(e => e.Kind != CalendarEventKind.Note && e.End > _r.WindowStart && e.Start < _r.WindowEnd).OrderBy(e => e.Start).ThenBy(e => e.Id))
            {
                _items.Add(new Item(e.Kind == CalendarEventKind.Meeting ? K.Meeting : K.Off, e.At) { EventId = e.Id, Audience = e.Audience });
            }

            var busy = _r.Events.Where(e => e.Kind != CalendarEventKind.Note).Select(e => e.At).ToList();
            foreach (var e in _r.Events.Where(e => e.Kind == CalendarEventKind.Meeting && e.End > _r.WindowStart && e.Start < _r.WindowEnd))
            {
                var (prep, wrap) = ShouldersOf(e.Audience);
                foreach (var piece in IntervalMath.Subtract([Interval.Of(e.Start.AddMinutes(-prep), prep)], busy))
                {
                    _items.Add(new Item(K.Prep, piece) { EventId = e.Id });
                }

                foreach (var piece in IntervalMath.Subtract([Interval.Of(e.End, wrap)], busy))
                {
                    _items.Add(new Item(K.WrapUp, piece) { EventId = e.Id });
                }
            }
        }

        private (int Prep, int Wrap) ShouldersOf(MeetingAudience audience) => audience switch
        {
            MeetingAudience.Client => (_s.ClientPrepMinutes, _s.ClientWrapUpMinutes),
            MeetingAudience.Internal => (_s.InternalPrepMinutes, _s.InternalWrapUpMinutes),
            _ => (0, 0),
        };

        private void KeepFixedBlocks()
        {
            foreach (var b in _r.Existing.Where(b => b.End > _r.WindowStart && b.Start < _r.WindowEnd).OrderBy(b => b.Start).ThenBy(b => b.Id))
            {
                var known = (b.TaskId is { } t && _tasks.ContainsKey(t)) || (b.RecurringId is { } x && _recurring.ContainsKey(x));
                var key = b.TaskId ?? b.RecurringId!.Value;
                var past = b.End <= _range.Start;
                var beyond = b.Start >= _range.End || b.End > _range.End;
                var inProgress = b.Start < _range.Start && b.End > _range.Start;

                if (past || beyond || (b.Pinned && known))
                {
                    Keep(b, b.At, known);
                }
                else if (inProgress)
                {
                    // Work under way runs to the next natural break: its end, or a few minutes from now if sooner.
                    var breakAt = Min(b.End, _range.Start.AddMinutes(_s.NaturalBreakMinutes));
                    Keep(b, new Interval(b.Start, known ? breakAt : _range.Start), known);
                    if (known && breakAt < b.End)
                    {
                        Previous(b, key).Add(new Interval(breakAt, b.End));
                    }
                }
                else if (known)
                {
                    Previous(b, key).Add(b.At);
                }

                // Blocks in the range for work that is no longer open simply go.
            }
        }

        private List<Interval> Previous(ExistingBlock b, Guid key)
        {
            var map = b.TaskId is { } ? _prevTask : _prevRecurring;
            return map.TryGetValue(key, out var list) ? list : map[key] = [];
        }

        private void Keep(ExistingBlock b, Interval at, bool known)
        {
            if (at.IsEmpty)
            {
                return;
            }

            _items.Add(new Item(K.Block, at)
            {
                TaskId = b.TaskId,
                RecurringId = b.RecurringId,
                ContextId = ContextOf(b.TaskId, b.RecurringId),
                Kept = true,
                Pinned = b.Pinned,
            });

            // Work done before now is already counted by the caller; only the part after now still uses effort.
            var afterNow = at.End > _r.Now ? new Interval(Max(at.Start, _r.Now), at.End).Minutes : 0;
            if (afterNow > 0 && known)
            {
                var map = b.TaskId is { } ? _keptAfterNowTask : _keptAfterNowRecurring;
                var key = b.TaskId ?? b.RecurringId!.Value;
                map[key] = map.GetValueOrDefault(key) + afterNow;
            }
        }

        private Guid? ContextOf(Guid? taskId, Guid? recurringId) =>
            taskId is { } t && _tasks.TryGetValue(t, out var task) ? task.ContextId
            : recurringId is { } x && _recurring.TryGetValue(x, out var r) ? r.ContextId
            : null;

        private void ReserveConstants()
        {
            foreach (var c in _r.Constants.Where(c => c.WindowEnd > _r.WindowStart && c.WindowStart < _r.WindowEnd)
                         .OrderBy(c => c.WindowStart).ThenBy(c => c.ConstantId))
            {
                var window = new Interval(c.WindowStart, c.WindowEnd);
                var workingPart = IntervalMath.Intersect(_working, [window]);
                if (workingPart.Count == 0 || c.DurationMinutes <= 0)
                {
                    continue;
                }

                var room = IntervalMath.Subtract(workingPart, _items.Select(i => i.At));
                var full = room.FirstOrDefault(i => i.Minutes >= c.DurationMinutes);
                if (!full.IsEmpty)
                {
                    _items.Add(new Item(K.Constant, Interval.Of(full.Start, c.DurationMinutes)) { ConstantId = c.ConstantId });
                    continue;
                }

                _constantsSqueezed.Add(c.ConstantId);
                var best = room.OrderByDescending(i => i.Minutes).ThenBy(i => i.Start).FirstOrDefault();
                if (!best.IsEmpty)
                {
                    _items.Add(new Item(K.Constant, best) { ConstantId = c.ConstantId, FullRoom = false });
                }
            }
        }

        // ---- Steps 3–8: placing work ----

        private void PlaceTask(SchedTask task)
        {
            if (!_processed.Add(task.Id))
            {
                return;
            }

            _inProgress.Add(task.Id);
            var notBefore = Max(_range.Start, task.NotBefore ?? _range.Start);
            foreach (var dep in task.DependsOn.Where(d => d != task.Id && _tasks.ContainsKey(d)).Distinct().Order())
            {
                if (_inProgress.Contains(dep))
                {
                    continue; // a dependency cycle: ignore the back edge
                }

                PlaceTask(_tasks[dep]);
                if (_notFullyPlaced.Contains(dep))
                {
                    _inProgress.Remove(task.Id);
                    MarkNotFitted(task, RemainingNeed(task), NotFittedReason.WaitingOnDependency);
                    return;
                }

                var depEnd = _items.Where(i => i.Kind == K.Block && i.TaskId == dep).Select(i => i.At.End).DefaultIfEmpty(notBefore).Max();
                notBefore = Max(notBefore, depEnd);
            }

            _inProgress.Remove(task.Id);
            var need = RemainingNeed(task);
            if (need <= 0 || SkipInInterrupt(task.Id, null))
            {
                ClassifyRisk(task);
                return;
            }

            var unit = UnitOf(task);
            int placed;
            if (task.Within is { } within)
            {
                var limit = Min(within, _range.End);
                var room = task.IsDeadlineBound || FreeMinutes(notBefore, _range.End) - _pendingRecurringMin >= need;
                placed = room && limit > notBefore ? PlaceUnit(unit, need, notBefore, limit, allowPartial: false, batch: !task.IsDeadlineBound) : 0;
            }
            else if (task.IsDeadlineBound)
            {
                var limits = new List<DateTimeOffset> { (task.TargetAt ?? task.DeadlineAt)!.Value };
                if (task.DeadlineAt is { } d && d > limits[^1])
                {
                    limits.Add(d);
                }

                if (_range.End > limits[^1])
                {
                    limits.Add(_range.End);
                }

                placed = 0;
                for (var i = 0; i < limits.Count && placed == 0; i++)
                {
                    placed = PlaceUnit(unit, need, notBefore, Min(limits[i], _range.End), allowPartial: i == limits.Count - 1, batch: false);
                }
            }
            else
            {
                // Keep room for recurring minimums that are still to be placed (step 8).
                var free = FreeMinutes(notBefore, _range.End);
                var wanted = Math.Min(need, Math.Max(0, free - _pendingRecurringMin));
                if (wanted < need && !unit.Splittable)
                {
                    wanted = 0;
                }

                placed = 0;
                if (wanted > 0 && task.DeadlineAt is { } deadline && deadline < _range.End)
                {
                    placed = PlaceUnit(unit, wanted, notBefore, deadline, allowPartial: false, batch: true);
                }

                if (placed == 0 && wanted > 0)
                {
                    placed = PlaceUnit(unit, wanted, notBefore, _range.End, allowPartial: true, batch: true);
                }

                if (placed < need)
                {
                    var reason = wanted < need && free >= need ? NotFittedReason.RoomKeptForRecurring : NotFittedReason.NoRoom;
                    MarkNotFitted(task, need - placed, reason);
                }

                ClassifyRisk(task);
                return;
            }

            if (placed < need)
            {
                MarkNotFitted(task, need - placed, NotFittedReason.NoRoom);
            }

            ClassifyRisk(task);
        }

        private void MarkNotFitted(SchedTask task, int missing, NotFittedReason reason)
        {
            _notFullyPlaced.Add(task.Id);
            _notFitted.Add(new NotFitted(task.Id, null, missing, reason));
        }

        private void ClassifyRisk(SchedTask task)
        {
            if (task.TargetAt is null && task.DeadlineAt is null)
            {
                return;
            }

            if (_notFullyPlaced.Contains(task.Id))
            {
                _atRisk.Add(new AtRisk(task.Id, RiskKind.NotPlaced, LastEnd(task.Id), task.TargetAt, task.DeadlineAt));
                return;
            }

            var end = LastEnd(task.Id);
            if (end is null)
            {
                return;
            }

            if (task.DeadlineAt is { } d && end > d)
            {
                _atRisk.Add(new AtRisk(task.Id, RiskKind.PastDeadline, end, task.TargetAt, task.DeadlineAt));
            }
            else if (task.TargetAt is { } t && end > t)
            {
                _atRisk.Add(new AtRisk(task.Id, RiskKind.PastTarget, end, task.TargetAt, task.DeadlineAt));
            }
        }

        private DateTimeOffset? LastEnd(Guid taskId)
        {
            var ends = _items.Where(i => i.Kind == K.Block && i.TaskId == taskId && i.At.End > _r.Now).Select(i => i.At.End).ToList();
            return ends.Count == 0 ? null : ends.Max();
        }

        private int RemainingNeed(SchedTask task) => task.RemainingMinutes - _keptAfterNowTask.GetValueOrDefault(task.Id);

        private int RemainingMin(SchedRecurring r) => Math.Max(0, r.MinMinutes - _keptAfterNowRecurring.GetValueOrDefault(r.Id));

        private int RecurringMinutesAfterNow(Guid id) =>
            _items.Where(i => i.Kind == K.Block && i.RecurringId == id && i.At.End > _r.Now)
                .Sum(i => new Interval(Max(i.At.Start, _r.Now), i.At.End).Minutes);

        /// <summary>An interrupt only re-places flexible work it displaced, never pulls in new flexible work.</summary>
        private bool SkipInInterrupt(Guid? taskId, Guid? recurringId)
        {
            if (!_r.Interrupt)
            {
                return false;
            }

            if (taskId is { } t)
            {
                return !_tasks[t].IsDeadlineBound && !_prevTask.ContainsKey(t);
            }

            return !_prevRecurring.ContainsKey(recurringId!.Value);
        }

        private void PlaceRecurring(SchedRecurring recurring)
        {
            var min = RemainingMin(recurring);
            _pendingRecurringMin -= min;
            if (SkipInInterrupt(null, recurring.Id))
            {
                return;
            }

            var unit = UnitOf(recurring);
            var placedMin = min > 0 ? PlaceUnit(unit, min, _range.Start, _range.End, allowPartial: true, batch: true) : 0;
            if (placedMin < min)
            {
                _recurringShort.Add(new RecurringShort(recurring.Id, RecurringMinutesAfterNow(recurring.Id), recurring.MinMinutes));
                _notFitted.Add(new NotFitted(null, recurring.Id, min - placedMin, NotFittedReason.NoRoom));
                return;
            }

            // Grow toward target while time remains, keeping room for other budgets' minimums.
            var growth = recurring.TargetMinutes - RecurringMinutesAfterNow(recurring.Id);
            var allowance = FreeMinutes(_range.Start, _range.End) - _pendingRecurringMin;
            var wanted = Math.Min(growth, allowance);
            if (wanted >= Math.Min(unit.MinBlock, growth) && wanted > 0)
            {
                PlaceUnit(unit, wanted, _range.Start, _range.End, allowPartial: true, batch: true);
            }
        }

        private static Unit UnitOf(SchedTask t) => new(t.Id, null, t.ContextId, Math.Max(1, t.MinBlockMinutes), t.Splittable);

        private static Unit UnitOf(SchedRecurring r) => new(null, r.Id, r.ContextId, Math.Max(1, r.MinBlockMinutes), true);

        /// <summary>
        /// Places <paramref name="need"/> minutes of a unit between <paramref name="notBefore"/> and <paramref name="limit"/>:
        /// first by keeping its previous slots (stability, unless reflowing), then in the earliest slots that fit its minimum block.
        /// All or nothing unless <paramref name="allowPartial"/>. Returns the minutes placed.
        /// </summary>
        private int PlaceUnit(Unit unit, int need, DateTimeOffset notBefore, DateTimeOffset limit, bool allowPartial, bool batch)
        {
            var snapshot = _items.Count;
            var kept = _r.Reflow ? 0 : KeepPrevious(unit, need, notBefore, limit);
            var placed = kept + (need > kept ? PlaceFresh(unit, need - kept, notBefore, limit, batch) : 0);
            if (placed < need && !allowPartial)
            {
                _items.RemoveRange(snapshot, _items.Count - snapshot);
                return 0;
            }

            return placed;
        }

        private int KeepPrevious(Unit unit, int need, DateTimeOffset notBefore, DateTimeOffset limit)
        {
            var previous = unit.TaskId is { } t ? _prevTask.GetValueOrDefault(t) : _prevRecurring.GetValueOrDefault(unit.RecurringId!.Value);
            if (previous is null || previous.Count == 0)
            {
                return 0;
            }

            var bounds = new Interval(Max(notBefore, _range.Start), Min(limit, _range.End));
            if (!unit.Splittable)
            {
                // A single slot of the same length, still free and still allowed: keep it exactly.
                var only = previous.OrderBy(p => p.Start).First();
                if (only.Minutes != need || !bounds.Contains(only) || !IsFreeWorking(only))
                {
                    return 0;
                }

                var (workStart, workEnd, sw) = WorkBounds(only, unit.ContextId);
                if (workStart != only.Start || workEnd < only.End)
                {
                    return 0;
                }

                Commit(unit, only, sw);
                return need;
            }

            var kept = 0;
            foreach (var p in previous.OrderBy(p => p.Start))
            {
                foreach (var part in IntervalMath.Subtract(IntervalMath.Intersect(_working, [p, bounds]), _items.Select(i => i.At)))
                {
                    var left = need - kept;
                    if (left <= 0)
                    {
                        return kept;
                    }

                    var (workStart, workEnd, sw) = WorkBounds(part, unit.ContextId);
                    var usable = new Interval(workStart, workEnd).Minutes;
                    var take = ChunkSize(usable, left, unit.MinBlock);
                    if (take <= 0)
                    {
                        continue;
                    }

                    Commit(unit, Interval.Of(workStart, take), sw);
                    kept += take;
                }
            }

            return kept;
        }

        private int PlaceFresh(Unit unit, int need, DateTimeOffset notBefore, DateTimeOffset limit, bool batch)
        {
            var segments = FreeSegments(notBefore, limit)
                .Select(seg => (seg, bounds: WorkBounds(seg, unit.ContextId)))
                .Select(x => (x.seg, x.bounds, usable: new Interval(x.bounds.Start, x.bounds.End).Minutes))
                .ToList();
            var wholeFits = segments.Where(x => x.usable >= Math.Max(need, unit.MinBlock)).ToList();

            // Step 7: batch by context. Before placing work alone, try a slot right after work in the same
            // context on the same day as the earliest option, so rank order within the day is kept.
            if (batch && unit.ContextId is { } ctx && wholeFits.Count > 0)
            {
                var firstUsable = segments.First(x => x.usable >= unit.MinBlock || x.usable >= need);
                var day = DayOf(firstUsable.seg.Start);
                var batched = wholeFits.FirstOrDefault(x => DayOf(x.seg.Start) == day && PredecessorIsSameContextBlock(x.seg.Start, ctx));
                if (batched.seg != default && (!unit.Splittable || DayOf(wholeFits[0].seg.Start) == day))
                {
                    Commit(unit, Interval.Of(batched.bounds.Start, need), batched.bounds.Switch);
                    return need;
                }
            }

            if (!unit.Splittable)
            {
                if (wholeFits.Count == 0)
                {
                    return 0;
                }

                Commit(unit, Interval.Of(wholeFits[0].bounds.Start, need), wholeFits[0].bounds.Switch);
                return need;
            }

            // Step 5: splittable work spans several blocks, each no shorter than its minimum, earliest first.
            var remaining = need;
            foreach (var (_, bounds, usable) in segments)
            {
                if (remaining <= 0)
                {
                    break;
                }

                var take = ChunkSize(usable, remaining, unit.MinBlock);
                if (take <= 0)
                {
                    continue;
                }

                Commit(unit, Interval.Of(bounds.Start, take), bounds.Switch);
                remaining -= take;
            }

            return need - remaining;
        }

        /// <summary>How much of <paramref name="left"/> to put in a slot of <paramref name="usable"/> minutes, never leaving a piece shorter than the minimum block.</summary>
        private static int ChunkSize(int usable, int left, int minBlock)
        {
            if (usable >= left)
            {
                // A piece smaller than the minimum block still needs a slot of at least the minimum.
                return usable >= minBlock ? left : 0;
            }

            if (usable < minBlock)
            {
                return 0;
            }

            var take = usable;
            if (left - take < minBlock)
            {
                take = left - minBlock;
            }

            return take >= minBlock ? take : 0;
        }

        private void Commit(Unit unit, Interval work, int switchMinutes)
        {
            if (switchMinutes > 0)
            {
                _items.Add(new Item(K.Switch, new Interval(work.Start.AddMinutes(-switchMinutes), work.Start)) { TaskId = unit.TaskId, RecurringId = unit.RecurringId });
            }

            _items.Add(new Item(K.Block, work) { TaskId = unit.TaskId, RecurringId = unit.RecurringId, ContextId = unit.ContextId });
        }

        // ---- Step 6: switch costs ----

        /// <summary>
        /// The work interval that fits in a free stretch once switch costs are reserved: in front of the block when
        /// the item before it is in another context, and at the end so the next block's switch still fits.
        /// </summary>
        private (DateTimeOffset Start, DateTimeOffset End, int Switch) WorkBounds(Interval free, Guid? context)
        {
            var start = free.Start;
            var sw = 0;
            var before = Predecessor(free.Start);
            if (before is not null)
            {
                sw = SwitchAfter(before, context);
                start = Max(start, before.At.End.AddMinutes(sw));
            }

            var end = free.End;
            var after = Successor(free.End);
            if (after is { Kind: K.Block } && after.ContextId != context && !_items.Any(i => i.Kind == K.Switch && i.At.End == after.At.Start))
            {
                end = Min(end, after.At.Start.AddMinutes(-Cost(after.ContextId)));
            }

            return (start, end > start ? end : start, sw);
        }

        private Item? Predecessor(DateTimeOffset t)
        {
            var day = DayBounds(t);
            return _items
                .Where(i => i.At.End <= t && i.At.End > t - Lookback && (day is null || i.At.End > day.Value.Start) && i.Kind != K.Switch)
                .OrderByDescending(i => i.At.End)
                .ThenBy(i => i.Kind == K.Block ? 0 : 1)
                .FirstOrDefault();
        }

        private Item? Successor(DateTimeOffset t)
        {
            var day = DayBounds(t);
            return _items
                .Where(i => i.At.Start >= t && i.At.Start < t + Lookback && (day is null || i.At.Start < day.Value.End) && i.Kind != K.Switch)
                .OrderBy(i => i.At.Start)
                .ThenBy(i => i.Kind == K.Block ? 0 : 1)
                .FirstOrDefault();
        }

        private bool PredecessorIsSameContextBlock(DateTimeOffset t, Guid context) =>
            _items.Any(i => i.Kind == K.Block && i.ContextId == context && i.At.End == t);

        private int SwitchAfter(Item before, Guid? context) => before.Kind switch
        {
            K.Block when before.ContextId != context => Cost(context),
            K.Meeting => Cost(context),
            _ => 0, // a wrap-up, prep, constant or time off already is the switch
        };

        private int Cost(Guid? context) =>
            context is { } c && _r.SwitchCosts.TryGetValue(c, out var minutes) ? minutes : _s.DefaultSwitchMinutes;

        // ---- Free time ----

        private List<Interval> FreeSegments(DateTimeOffset notBefore, DateTimeOffset limit)
        {
            var bounds = new Interval(Max(notBefore, _range.Start), Min(limit, _range.End));
            if (bounds.IsEmpty)
            {
                return [];
            }

            return IntervalMath.Subtract(IntervalMath.Intersect(_working, [bounds]), _items.Select(i => i.At))
                .Where(i => i.Minutes >= _s.MinSlotMinutes)
                .ToList();
        }

        private int FreeMinutes(DateTimeOffset notBefore, DateTimeOffset limit) => FreeSegments(notBefore, limit).Sum(i => i.Minutes);

        private bool IsFreeWorking(Interval i) =>
            IntervalMath.TotalMinutes(IntervalMath.Intersect(_working, [i])) == i.Minutes && !_items.Any(x => x.At.Overlaps(i));

        private Interval? DayBounds(DateTimeOffset t)
        {
            foreach (var d in _r.Days)
            {
                if (d.Start <= t && t <= d.End)
                {
                    return d.Bounds;
                }
            }

            return null;
        }

        private DateOnly? DayOf(DateTimeOffset t) => _r.Days.FirstOrDefault(d => d.Start <= t && t < d.End)?.Date;

        // ---- Step 10: the report ----

        private SchedulePlan BuildPlan()
        {
            var pieces = _items.Where(i => i.Kind == K.Block).OrderBy(i => i.At.Start).ThenBy(i => i.TaskId ?? i.RecurringId).ToList();
            var blocks = Merge(pieces);
            var existingByKey = _r.Existing.ToLookup(b => (b.TaskId, b.RecurringId, b.Start, b.End));
            var parts = blocks.GroupBy(b => (b.TaskId, b.RecurringId)).ToDictionary(g => g.Key, g => g.OrderBy(b => b.At.Start).ToList());
            var planned = blocks.Select(b =>
            {
                var siblings = parts[(b.TaskId, b.RecurringId)];
                return new PlannedBlock
                {
                    TaskId = b.TaskId,
                    RecurringId = b.RecurringId,
                    Start = b.At.Start,
                    End = b.At.End,
                    Pinned = b.Pinned,
                    Kept = b.Kept,
                    Part = siblings.IndexOf(b) + 1,
                    PartCount = siblings.Count,
                    ContextId = b.ContextId,
                    ExistingId = existingByKey[(b.TaskId, b.RecurringId, b.At.Start, b.At.End)].FirstOrDefault()?.Id,
                };
            }).ToList();

            var constants = _items.Where(i => i.Kind == K.Constant)
                .Select(i => new ReservedConstant(i.ConstantId!.Value, i.At.Start, i.At.End, i.FullRoom)).ToList();
            var shoulders = ComputeShoulders(blocks);
            var occupied = _items.Where(i => i.Kind is not K.Switch and not K.Prep and not K.WrapUp and not K.Block).Select(i => i.At)
                .Concat(blocks.Select(b => b.At))
                .Concat(shoulders.Select(s => s.At));
            var free = IntervalMath.Subtract(_working, occupied).Where(i => i.Minutes >= _s.MinSlotMinutes).ToList();

            var days = _r.Days.Select(d => Summarise(d, planned, shoulders, constants, free)).ToList();
            return new SchedulePlan
            {
                Blocks = planned,
                Shoulders = shoulders,
                Constants = constants,
                Free = free,
                Days = days,
                Report = new ScheduleReport
                {
                    NotFitted = _notFitted,
                    AtRisk = _atRisk,
                    SwitchCount = shoulders.Count(s => s.Kind == ShoulderKind.Switch),
                    Moves = Moves(pieces),
                    RecurringShort = _recurringShort,
                    ConstantsSqueezed = _constantsSqueezed,
                },
            };
        }

        /// <summary>Pieces of the same work that touch become one block (a kept head and its re-planned tail, say).</summary>
        private static List<Item> Merge(List<Item> pieces)
        {
            var result = new List<Item>();
            foreach (var p in pieces)
            {
                var last = result.LastOrDefault(x => x.TaskId == p.TaskId && x.RecurringId == p.RecurringId);
                if (last is not null && last.At.End == p.At.Start && last.Pinned == p.Pinned)
                {
                    result[result.IndexOf(last)] = last with { At = new Interval(last.At.Start, p.At.End), Kept = last.Kept && p.Kept };
                }
                else
                {
                    result.Add(p);
                }
            }

            return [.. result.OrderBy(i => i.At.Start).ThenBy(i => i.TaskId ?? i.RecurringId)];
        }

        /// <summary>The shoulders of the final timeline: a switch in front of each block whose context differs from the work before it, prep and wrap-up around meetings.</summary>
        private List<Shoulder> ComputeShoulders(List<Item> blocks)
        {
            var result = new List<Shoulder>();
            var meetings = _items.Where(i => i.Kind == K.Meeting).ToList();
            foreach (var m in meetings)
            {
                var (prep, wrap) = ShouldersOf(m.Audience);
                if (prep > 0)
                {
                    result.Add(new Shoulder(ShoulderKind.Prep, m.At.Start.AddMinutes(-prep), m.At.Start, prep, null, m.EventId));
                }

                if (wrap > 0)
                {
                    result.Add(new Shoulder(ShoulderKind.WrapUp, m.At.End, m.At.End.AddMinutes(wrap), wrap, null, m.EventId));
                }
            }

            var timeline = _items.Where(i => i.Kind is K.Meeting or K.Constant or K.Off).Concat(blocks).ToList();
            foreach (var b in blocks)
            {
                var day = DayBounds(b.At.Start);
                var before = timeline
                    .Where(i => !ReferenceEquals(i, b) && i.At.End <= b.At.Start && (day is null ? i.At.End > b.At.Start - Lookback : i.At.End > day.Value.Start))
                    .OrderByDescending(i => i.At.End)
                    .ThenBy(i => i.Kind == K.Block ? 0 : 1)
                    .FirstOrDefault();
                if (before is null)
                {
                    continue;
                }

                var switches = before.Kind switch
                {
                    K.Block => before.ContextId != b.ContextId,
                    K.Meeting => ShouldersOf(before.Audience).Wrap == 0,
                    _ => false,
                };
                if (!switches)
                {
                    continue;
                }

                var minutes = Cost(b.ContextId);
                var start = Max(before.At.End, b.At.Start.AddMinutes(-minutes));
                result.Add(new Shoulder(ShoulderKind.Switch, start, b.At.Start, minutes, b.ContextId, null));
            }

            return [.. result.OrderBy(s => s.Start).ThenBy(s => s.Kind)];
        }

        private DaySummary Summarise(PlanDay day, List<PlannedBlock> blocks, List<Shoulder> shoulders, List<ReservedConstant> constants, List<Interval> free)
        {
            var bounds = day.Bounds;
            int Clip(Interval i) => i.Intersect(bounds)?.Minutes ?? 0;
            var inDay = shoulders.Where(s => bounds.Contains(s.Start)).ToList();
            var working = IntervalMath.TotalMinutes(IntervalMath.Intersect(_working, [bounds]));
            var constantMinutes = constants.Where(c => bounds.Contains(c.Start)).Sum(c => c.Minutes);
            return new DaySummary
            {
                Date = day.Date,
                WorkingMinutes = working,
                AvailableMinutes = Math.Max(0, working - constantMinutes),
                MeetingMinutes = _items.Where(i => i.Kind == K.Meeting).Sum(i => Clip(i.At)),
                TaskMinutes = blocks.Sum(b => Clip(b.At)),
                SwitchCount = inDay.Count(s => s.Kind == ShoulderKind.Switch),
                SwitchMinutes = inDay.Where(s => s.Kind == ShoulderKind.Switch).Sum(s => s.Minutes),
                PrepMinutes = inDay.Where(s => s.Kind == ShoulderKind.Prep).Sum(s => s.Minutes),
                WrapUpMinutes = inDay.Where(s => s.Kind == ShoulderKind.WrapUp).Sum(s => s.Minutes),
                FreeMinutes = free.Sum(Clip),
                ConstantMinutes = constantMinutes,
            };
        }

        /// <summary>Every block that changed since the last plan, with the cause.</summary>
        private List<PlanMove> Moves(List<Item> blocks)
        {
            var fresh = blocks.Where(b => !b.Kept).ToList();
            var keys = _prevTask.Keys.Select(k => (Task: (Guid?)k, Rec: (Guid?)null))
                .Concat(_prevRecurring.Keys.Select(k => (Task: (Guid?)null, Rec: (Guid?)k)))
                .Concat(fresh.Select(b => (Task: b.TaskId, Rec: b.RecurringId)))
                .Distinct()
                .OrderBy(k => k.Task ?? k.Rec)
                .ToList();

            var moves = new List<PlanMove>();
            foreach (var (taskId, recId) in keys)
            {
                var before = (taskId is { } t ? _prevTask.GetValueOrDefault(t) : _prevRecurring.GetValueOrDefault(recId!.Value))?.OrderBy(i => i.Start).ToList() ?? [];
                var after = fresh.Where(b => b.TaskId == taskId && b.RecurringId == recId).Select(b => b.At).OrderBy(i => i.Start).ToList();
                if (before.SequenceEqual(after))
                {
                    continue;
                }

                if (before.Count == 0)
                {
                    moves.Add(new PlanMove { TaskId = taskId, RecurringId = recId, Kind = MoveKind.Added, Cause = MoveCause.New, After = after });
                    continue;
                }

                var kind = after.Count == 0 ? MoveKind.Unscheduled
                    : after.Count > before.Count ? MoveKind.Split
                    : IntervalMath.TotalMinutes(after) < IntervalMath.TotalMinutes(before) ? MoveKind.Shrunk
                    : MoveKind.Moved;
                var move = new PlanMove { TaskId = taskId, RecurringId = recId, Kind = kind, Cause = MoveCause.Reshuffled, Before = before, After = after };
                moves.Add(WithCause(move, before, after, taskId, recId));
            }

            return moves;
        }

        private PlanMove WithCause(PlanMove move, List<Interval> before, List<Interval> after, Guid? taskId, Guid? recId)
        {
            var taker = _items
                .Where(i => before.Any(b => b.Overlaps(i.At)) && !(i.TaskId == taskId && i.RecurringId == recId && i.Kind is K.Block or K.Switch))
                .OrderBy(i => i.At.Start)
                .ThenBy(i => i.Kind)
                .FirstOrDefault();
            if (taker is null)
            {
                var need = taskId is { } t && _tasks.TryGetValue(t, out var task) ? RemainingNeed(task) : (int?)null;
                var cause = need is { } n && n != IntervalMath.TotalMinutes(before) ? MoveCause.EffortChanged
                    : after.Count == 0 ? MoveCause.NoRoom
                    : MoveCause.Reshuffled;
                return move with { Cause = cause };
            }

            return taker.Kind switch
            {
                K.Meeting or K.Off or K.Prep or K.WrapUp => move with { Cause = MoveCause.CalendarEvent, CauseEventId = taker.EventId },
                K.Constant => move with { Cause = MoveCause.Constant },
                _ when taker.TaskId is { } other && _tasks.TryGetValue(other, out var o) && o.IsDeadlineBound =>
                    move with { Cause = MoveCause.DeadlineWork, CauseTaskId = other },
                _ => move with { Cause = MoveCause.HigherPriority, CauseTaskId = taker.TaskId, CauseRecurringId = taker.RecurringId },
            };
        }

        private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

        private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
    }
}
