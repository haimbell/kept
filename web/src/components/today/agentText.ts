import type { AgentDayRun } from '../../api/agents'
import type { AgentBar, AgentFold, AgentLine } from '../../lib/agentDay'
import { formatTime } from '../../lib/time'

type T = (key: string, values?: Record<string, unknown>) => string

/** "platform-api#212": the issue or PR without its owner, else the repo. */
export const threadLabel = (run: AgentDayRun) => (run.thread ?? run.repo).replace(/^[^/]+\//, '')

/** "PR #91", from the pull request's URL. */
export function prLabel(run: AgentDayRun, t: T): string | null {
  const n = run.pullRequestUrl?.match(/\/pull\/(\d+)/)?.[1]
  return n ? t('today.agents.pr', { n }) : null
}

const weekday = (instant: string, timeZone: string, locale: string) => new Intl.DateTimeFormat(locale, { timeZone, weekday: 'short' }).format(new Date(instant))

/**
 * "09:40–now" or "09:00–10:10": the bar's part of the day. A run that started on an earlier day and is at it again:
 * "since 05:15", with "started Tue" as its chip (#183), not "05:15–now" beside "since Tue".
 */
export function barRange(bar: AgentBar, timeZone: string, locale: string, t: T): string {
  const time = (i: string) => formatTime(i, timeZone, locale)
  if (bar.carried && bar.live) return t('today.agents.sinceTime', { time: time(bar.start) })
  return `${time(bar.start)}–${bar.live ? t('today.agents.now') : time(bar.end)}`
}

/** Where the run stands: working (heard N min ago), idle since 10:05, or finished · review. */
export function barState(bar: AgentBar, now: string | null, timeZone: string, locale: string, t: T, short = false): { label: string; cls: 'working' | 'idle' | 'finished' } {
  const run = bar.run
  // A part that ended before the run did (it went on the next day): where it stood at the end of that part.
  if (!bar.live && Date.parse(run.finishedAt ?? run.lastSeenAt) > Date.parse(bar.end)) return { label: t('today.agents.continued', { day: weekday(run.finishedAt ?? run.lastSeenAt, timeZone, locale) }), cls: 'idle' }
  if (run.state === 'finished') return { label: t('today.agents.finished'), cls: 'finished' }
  if (run.state === 'idle') return { label: t('today.agents.idle', { time: formatTime(run.lastSeenAt, timeZone, locale) }), cls: 'idle' }
  const n = Math.max(0, Math.round(((now ? Date.parse(now) : Date.now()) - Date.parse(run.lastSeenAt)) / 60_000))
  return { label: short ? t('today.agents.working') : t('today.agents.heard', { n }), cls: 'working' }
}

/** "since Mon" for a bar that began on an earlier day; "started Mon" for a live one, whose range says "since 05:15". */
export const carriedFrom = (bar: AgentBar, timeZone: string, locale: string, t: T) =>
  bar.carried ? t(bar.live ? 'today.agents.startedDay' : 'today.agents.startedOn', { day: weekday(bar.run.startedAt, timeZone, locale) }) : null

/** "merged", "closed in GitHub", "finished Mon · review" (or "finished 10:05 · review" today), "idle since Mon". */
export function lineState(line: AgentLine, timeZone: string, locale: string, t: T): string {
  if (line.kind === 'merged' || line.kind === 'closed') return t(`today.agents.${line.kind}`)
  const when = line.today ? formatTime(line.since, timeZone, locale) : weekday(line.since, timeZone, locale)
  return t(line.kind === 'idle' ? 'today.agents.idleSince' : 'today.agents.finishedOn', { day: when })
}

/** The folded row: "2 to review · 1 merged", and the closed and idle ones when there are any. */
export function foldLabel(fold: AgentFold, t: T): string {
  const parts = (['review', 'merged', 'closed', 'idle'] as const).filter((k) => fold[k] > 0).map((k) => t(`today.agents.fold.${k}`, { n: fold[k] }))
  return parts.join(' · ')
}
