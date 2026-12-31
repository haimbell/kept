import type { AgentDayRun } from '../api/agents'
import type { ClosedForYou } from '../api/closedForYou'
import { personPlan } from './person'

/**
 * Dana's coding agents (GET /api/agent-runs?date=), on Tuesday 1 December at 10:30 (MOCK_NOW): the TrafficKnights API
 * side still going and its web side done earlier (the task shows its latest run), a billing migration from Monday that is
 * at it again this morning and isn't in her plan this week, one idle since Monday waiting on a client, one finished Monday
 * that she hasn't reviewed yet, one whose PR was merged in GitHub, so Kept closed its task (#192, under "Closed for you"),
 * and one whose PR was closed without merging, so it only looks done and she decides (#183).
 */
type Run = Omit<AgentDayRun, 'dayFrom' | 'dayTo'> & { heard: Record<string, [from: string, to: string]> }
/** heard: per day (local date), when it was first and last heard from that day; the API keeps that from the heartbeats. */
const run = (r: Partial<Run> & Pick<Run, 'id' | 'taskId' | 'taskTitle' | 'repo' | 'thread' | 'state' | 'startedAt' | 'lastSeenAt' | 'heard'>): Run => ({
  branch: r.thread?.split('#')[1] ? `issue-${r.thread.split('#')[1]}` : 'main', client: 'Claude Code', finishedAt: null, summary: null, pullRequestUrl: null, taskPlanned: true,
  taskOpen: true, doneInSource: null, doneSignalId: null, ...r,
})

export const agentRuns: Run[] = [
  run({ id: 'ag1', taskId: 'task-trafficknights', taskTitle: 'Onboard TrafficKnights brands onto the platform', repo: 'acme/platform-api', thread: 'acme/platform-api#212',
    state: 'working', startedAt: '2026-12-01T07:40:00Z', lastSeenAt: '2026-12-01T08:27:00Z', heard: { '2026-12-01': ['2026-12-01T07:40:00Z', '2026-12-01T08:27:00Z'] } }),
  run({ id: 'ag2', taskId: 'task-trafficknights', taskTitle: 'Onboard TrafficKnights brands onto the platform', repo: 'acme/platform-web', thread: 'acme/platform-web#88',
    state: 'finished', startedAt: '2026-12-01T07:00:00Z', lastSeenAt: '2026-12-01T08:10:00Z', finishedAt: '2026-12-01T08:10:00Z', heard: { '2026-12-01': ['2026-12-01T07:00:00Z', '2026-12-01T08:10:00Z'] },
    summary: 'Brand picker lists the four TrafficKnights brands; tracking links shown per brand.', pullRequestUrl: 'https://github.com/acme/platform-web/pull/91' }),
  run({ id: 'ag3', taskId: 'task-billing-exports', taskTitle: 'Move billing exports to the new schema', repo: 'acme/billing', thread: 'acme/billing#57', taskPlanned: false,
    state: 'working', startedAt: '2026-11-30T12:20:00Z', lastSeenAt: '2026-12-01T08:26:00Z',
    heard: { '2026-11-30': ['2026-11-30T12:20:00Z', '2026-11-30T16:05:00Z'], '2026-12-01': ['2026-12-01T06:05:00Z', '2026-12-01T08:26:00Z'] } }),
  run({ id: 'ag4', taskId: 'task-postback-limit', taskTitle: 'Rate-limit the affiliate postback endpoint', repo: 'acme/platform-api', thread: 'acme/platform-api#219',
    state: 'idle', startedAt: '2026-11-30T07:10:00Z', lastSeenAt: '2026-11-30T09:45:00Z', heard: { '2026-11-30': ['2026-11-30T07:10:00Z', '2026-11-30T09:45:00Z'] } }),
  run({ id: 'ag5', taskId: 'task-sso-redirect', taskTitle: 'Fix SSO redirect for Quillon', repo: 'acme/platform-web', thread: 'acme/platform-web#84', taskPlanned: false,
    state: 'finished', startedAt: '2026-11-30T10:30:00Z', lastSeenAt: '2026-11-30T12:40:00Z', finishedAt: '2026-11-30T12:40:00Z', heard: { '2026-11-30': ['2026-11-30T10:30:00Z', '2026-11-30T12:40:00Z'] },
    summary: 'Redirect keeps the tenant on SSO login.', pullRequestUrl: 'https://github.com/acme/platform-web/pull/86' }),
  run({ id: 'ag6', taskId: 'task-payout-csv', taskTitle: 'CSV export for affiliate payouts', repo: 'acme/platform-api', thread: 'acme/platform-api#205',
    state: 'finished', startedAt: '2026-11-30T13:00:00Z', lastSeenAt: '2026-11-30T15:20:00Z', finishedAt: '2026-11-30T15:20:00Z', heard: { '2026-11-30': ['2026-11-30T13:00:00Z', '2026-11-30T15:20:00Z'] },
    summary: 'Payouts export as CSV per affiliate.', pullRequestUrl: 'https://github.com/acme/platform-api/pull/207', taskOpen: false }),
  run({ id: 'ag7', taskId: 'task-payout-banner', taskTitle: 'Payout banner on the affiliate dashboard', repo: 'acme/platform-web', thread: 'acme/platform-web#80',
    state: 'finished', startedAt: '2026-11-30T09:00:00Z', lastSeenAt: '2026-11-30T10:10:00Z', finishedAt: '2026-11-30T10:10:00Z', heard: { '2026-11-30': ['2026-11-30T09:00:00Z', '2026-11-30T10:10:00Z'] },
    summary: 'Banner shows the next payout date.', pullRequestUrl: 'https://github.com/acme/platform-web/pull/82', doneInSource: 'closed', doneSignalId: 'in-closed-82' }),
]

/** What Kept closed for Dana this morning because GitHub says it's done (GET /api/github/closed, #192). */
export const closedForYou: ClosedForYou[] = [
  { id: 'task-payout-csv', title: 'CSV export for affiliate payouts', url: 'https://github.com/acme/platform-api/pull/207', closedAs: 'merged', closedAt: '2026-12-01T07:05:00Z' },
  { id: 'task-webhook-retries', title: 'Cap webhook retries for partner postbacks', url: 'https://github.com/acme/platform-api/issues/198', closedAs: 'completed', closedAt: '2026-12-01T07:05:00Z' },
  { id: 'task-brand-logos', title: 'Brand logos missing on the partner report', url: 'https://github.com/acme/platform-web/pull/79', closedAs: 'merged', closedAt: '2026-12-01T08:12:00Z' },
]

/**
 * The runs that touch the day (date in Asia/Jerusalem, +02:00): started before it ends, and not finished before it began
 * unless awaiting review. One per task, as the API does: its latest run, one heard from that day first.
 */
export function agentRunsOn(date: string | null): AgentDayRun[] {
  const day = date ?? '2026-12-01'
  const end = Date.parse(`${day}T00:00:00+02:00`) + 24 * 3_600_000
  const runs = agentRuns
    .filter((r) => Date.parse(r.startedAt) < end)
    .map(({ heard, ...r }) => ({ ...r, taskId: planned(r.taskTitle) ?? r.taskId, dayFrom: heard[day]?.[0] ?? null, dayTo: heard[day]?.[1] ?? null }))
  const latest = new Map<string, AgentDayRun>()
  for (const r of runs) {
    const had = latest.get(r.taskId)
    if (!had || Number(!!r.dayFrom) - Number(!!had.dayFrom) > 0 || (!!r.dayFrom === !!had.dayFrom && Date.parse(r.lastSeenAt) > Date.parse(had.lastSeenAt))) latest.set(r.taskId, r)
  }
  return [...latest.values()]
}

/** A run on a planned task opens that task's card: its id in the sample week. */
const planned = (title: string) => personPlan.week.days.flatMap((d) => d.blocks).find((b) => b.task?.title === title)?.task?.id
