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

/** A run that did nothing this day: idle since an earlier day, or finished earlier and waiting for your review. One line, no bar. */
export interface AgentLine {
  run: AgentDayRun
  kind: 'idle' | 'review'
  since: string
}

const ms = (iso: string) => Date.parse(iso)
const iso = (t: number) => new Date(t).toISOString()

/**
 * Splits the day's runs (agentsApi.day) into bars and lines. A run never moves and never takes room in the plan: each
 * day shows the part of it that happened that day, from when it was first heard that day to when it was last heard (a
 * working run's bar goes on to now). A run that was quiet all day (idle since an earlier day, or finished earlier and
 * waiting for your review) is a line, not a long bar.
 */
export function agentDay(runs: AgentDayRun[], dayStart: string, dayEnd: string, now: string | null): { bars: AgentBar[]; lines: AgentLine[] } {
  const from = ms(dayStart)
  const to = ms(dayEnd)
  const at = now ? ms(now) : Date.now()
  const bars: AgentBar[] = []
  const lines: AgentLine[] = []
  for (const run of runs) {
    if (!run.dayFrom || !run.dayTo) {
      if (ms(run.startedAt) < from) lines.push({ run, kind: run.state === 'finished' ? 'review' : 'idle', since: run.finishedAt ?? run.lastSeenAt })
      continue
    }
    const start = Math.max(from, ms(run.dayFrom))
    const live = run.state === 'working' && from <= at && at < to
    const end = Math.min(to, live ? Math.max(at, ms(run.dayTo)) : ms(run.dayTo))
    bars.push({ run, start: iso(start), end: iso(Math.max(end, start + 60_000)), carried: ms(run.startedAt) < from, live })
  }
  bars.sort((a, b) => ms(a.start) - ms(b.start))
  lines.sort((a, b) => ms(a.since) - ms(b.since))
  return { bars, lines }
}
