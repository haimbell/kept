import type { AgentDayRun } from '../api/agents'

/** A run's part of one day, drawn as a bar on the My agents lane: from when it started (or the day began) to its end that day. */
export interface AgentBar {
  run: AgentDayRun
  start: string
  end: string
  /** It started on an earlier day: the bar is only this day's part. */
  carried: boolean
  /** Still going at the bar's end: working until now. */
  live: boolean
}

/**
 * A task whose agent isn't at it and that waits on you: idle since an earlier day, finished and waiting for your review,
 * or its PR merged (or issue closed) in GitHub so it looks done. One row in the folded list, no bar.
 */
export interface AgentLine {
  run: AgentDayRun
  kind: 'idle' | 'review' | 'merged' | 'closed'
  since: string
  /** Since this day: say the time, not the weekday. */
  today: boolean
}

/** The folded list's one-line summary: how many wait for review, how many look done in GitHub, how many sit idle. */
export interface AgentFold {
  review: number
  merged: number
  closed: number
  idle: number
}

const ms = (iso: string) => Date.parse(iso)
const iso = (t: number) => new Date(t).toISOString()

/**
 * Splits the day's runs (agentsApi.day, one per task) into bars and lines. A run never moves and never takes room in the
 * plan: each day shows the part of it that happened that day, from when it was first heard that day to when it was last
 * heard (a working run's bar goes on to now). What waits on you (a task whose run is finished or idle, or merged in GitHub)
 * is a line in one folded list, not a stack of rows above the hours (#183); a finished run heard this day keeps its bar too.
 */
export function agentDay(runs: AgentDayRun[], dayStart: string, dayEnd: string, now: string | null): { bars: AgentBar[]; lines: AgentLine[]; fold: AgentFold } {
  const from = ms(dayStart)
  const to = ms(dayEnd)
  const at = now ? ms(now) : Date.now()
  const bars: AgentBar[] = []
  const lines: AgentLine[] = []
  for (const run of runs) {
    const quiet = !run.dayFrom || !run.dayTo
    if (quiet && ms(run.startedAt) >= from) continue
    if (!quiet) {
      const start = Math.max(from, ms(run.dayFrom!))
      const live = run.state === 'working' && from <= at && at < to
      const end = Math.min(to, live ? Math.max(at, ms(run.dayTo!)) : ms(run.dayTo!))
      bars.push({ run, start: iso(start), end: iso(Math.max(end, start + 60_000)), carried: ms(run.startedAt) < from, live })
    }
    // Waits on you: looks done in GitHub, finished, or (quiet all day) idle. Marked done: nothing left to do.
    if (!run.taskOpen) continue
    const since = run.finishedAt ?? run.lastSeenAt
    const kind = run.doneInSource ?? (run.state === 'finished' ? 'review' : quiet ? 'idle' : null)
    if (kind) lines.push({ run, kind, since, today: ms(since) >= from })
  }
  bars.sort((a, b) => ms(a.start) - ms(b.start))
  // Merged first (one click to settle), then the reviews, then the idle ones; oldest first within each.
  const order = { merged: 0, closed: 1, review: 2, idle: 3 }
  lines.sort((a, b) => order[a.kind] - order[b.kind] || ms(a.since) - ms(b.since))
  const fold: AgentFold = { review: 0, merged: 0, closed: 0, idle: 0 }
  for (const l of lines) fold[l.kind]++
  return { bars, lines, fold }
}
