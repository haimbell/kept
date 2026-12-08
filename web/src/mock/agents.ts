import type { AgentDayRun } from '../api/agents'
import { personPlan } from './person'

/**
 * Dana's coding agents (GET /api/agent-runs?date=), on Tuesday 1 December at 10:30 (MOCK_NOW): the TrafficKnights API
 * side still going and its web side done for review (as on the task card), a billing migration that isn't in her plan
 * this week, one idle since Monday waiting on a client, and one finished Monday that she hasn't reviewed yet.
 */
type Run = Omit<AgentDayRun, 'dayFrom' | 'dayTo'> & { heard: Record<string, [from: string, to: string]> }
/** heard: per day (local date), when it was first and last heard from that day; the API keeps that from the heartbeats. */
const run = (r: Partial<Run> & Pick<Run, 'id' | 'taskId' | 'taskTitle' | 'repo' | 'thread' | 'state' | 'startedAt' | 'lastSeenAt' | 'heard'>): Run => ({
  branch: r.thread?.split('#')[1] ? `issue-${r.thread.split('#')[1]}` : 'main', client: 'Claude Code', finishedAt: null, summary: null, pullRequestUrl: null, taskPlanned: true, ...r,
})

export const agentRuns: Run[] = [
  run({ id: 'ag1', taskId: 'task-trafficknights', taskTitle: 'Onboard TrafficKnights brands onto the platform', repo: 'acme/platform-api', thread: 'acme/platform-api#212',
    state: 'working', startedAt: '2026-12-01T07:40:00Z', lastSeenAt: '2026-12-01T08:27:00Z', heard: { '2026-12-01': ['2026-12-01T07:40:00Z', '2026-12-01T08:27:00Z'] } }),
  run({ id: 'ag2', taskId: 'task-trafficknights', taskTitle: 'Onboard TrafficKnights brands onto the platform', repo: 'acme/platform-web', thread: 'acme/platform-web#88',
    state: 'finished', startedAt: '2026-12-01T07:00:00Z', lastSeenAt: '2026-12-01T08:10:00Z', finishedAt: '2026-12-01T08:10:00Z', heard: { '2026-12-01': ['2026-12-01T07:00:00Z', '2026-12-01T08:10:00Z'] },
    summary: 'Brand picker lists the four TrafficKnights brands; tracking links shown per brand.', pullRequestUrl: 'https://github.com/acme/platform-web/pull/91' }),
  run({ id: 'ag3', taskId: 'task-billing-exports', taskTitle: 'Move billing exports to the new schema', repo: 'acme/billing', thread: 'acme/billing#57', taskPlanned: false,
    state: 'finished', startedAt: '2026-11-30T12:20:00Z', lastSeenAt: '2026-12-01T07:35:00Z', finishedAt: '2026-12-01T07:35:00Z',
    heard: { '2026-11-30': ['2026-11-30T12:20:00Z', '2026-11-30T16:05:00Z'], '2026-12-01': ['2026-12-01T06:05:00Z', '2026-12-01T07:35:00Z'] },
    summary: 'Exports write to the new schema; old columns kept for a month.', pullRequestUrl: 'https://github.com/acme/billing/pull/60' }),
  run({ id: 'ag4', taskId: 'task-postback-limit', taskTitle: 'Rate-limit the affiliate postback endpoint', repo: 'acme/platform-api', thread: 'acme/platform-api#219',
    state: 'idle', startedAt: '2026-11-30T07:10:00Z', lastSeenAt: '2026-11-30T09:45:00Z', heard: { '2026-11-30': ['2026-11-30T07:10:00Z', '2026-11-30T09:45:00Z'] } }),
  run({ id: 'ag5', taskId: 'task-sso-redirect', taskTitle: 'Fix SSO redirect for Blexr', repo: 'acme/platform-web', thread: 'acme/platform-web#84', taskPlanned: false,
    state: 'finished', startedAt: '2026-11-30T10:30:00Z', lastSeenAt: '2026-11-30T12:40:00Z', finishedAt: '2026-11-30T12:40:00Z', heard: { '2026-11-30': ['2026-11-30T10:30:00Z', '2026-11-30T12:40:00Z'] },
    summary: 'Redirect keeps the tenant on SSO login.', pullRequestUrl: 'https://github.com/acme/platform-web/pull/86' }),
]

/** The runs that touch the day (date in Asia/Jerusalem, +02:00): started before it ends, and not finished before it began unless awaiting review. */
export function agentRunsOn(date: string | null): AgentDayRun[] {
  const day = date ?? '2026-12-01'
  const end = Date.parse(`${day}T00:00:00+02:00`) + 24 * 3_600_000
  return agentRuns
    .filter((r) => Date.parse(r.startedAt) < end)
    .map(({ heard, ...r }) => ({ ...r, taskId: planned(r.taskTitle) ?? r.taskId, dayFrom: heard[day]?.[0] ?? null, dayTo: heard[day]?.[1] ?? null }))
}

/** A run on a planned task opens that task's card: its id in the sample week. */
const planned = (title: string) => personPlan.week.days.flatMap((d) => d.blocks).find((b) => b.task?.title === title)?.task?.id
