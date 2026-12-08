import type { AgentDayRun } from '../../api/agents'
import type { AgentBar, AgentLine } from '../../lib/agentDay'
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

/** "09:40–now" or "09:00–10:10": the bar's part of the day. */
export function barRange(bar: AgentBar, timeZone: string, locale: string, t: T): string {
  const time = (i: string) => formatTime(i, timeZone, locale)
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

/** "since Mon" for a bar that began on an earlier day. */
export const carriedFrom = (bar: AgentBar, timeZone: string, locale: string, t: T) =>
  bar.carried ? t('today.agents.startedOn', { day: weekday(bar.run.startedAt, timeZone, locale) }) : null

/** "idle since Mon" or "finished Mon · review" for a run that was quiet all day. */
export const lineState = (line: AgentLine, timeZone: string, locale: string, t: T) =>
  t(line.kind === 'idle' ? 'today.agents.idleSince' : 'today.agents.finishedOn', { day: weekday(line.since, timeZone, locale) })
