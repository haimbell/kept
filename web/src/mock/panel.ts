import type { TaskPanel } from '../api/member'
import { MOCK_NOW } from './org'
import { agentRuns } from './agents'
import { personPlan } from './person'

/**
 * The task card for Dana's own blocks (GET /api/tasks/{id}/panel), built from the block plus what's below. Shaped like
 * the beta: work a chat assistant added with a title only ("Explore new content ideas…", the Darren case), work it added with
 * context, and work someone gave her.
 */
const shift = (iso: string, minutes: number) => new Date(new Date(iso).getTime() + minutes * 60_000).toISOString()

const extra: Record<string, Partial<TaskPanel>> = {
  'Explore new content ideas and marketing opportunities': { origin: 'mcp', notes: null, createdAt: '2026-11-30T11:18:00Z' },
  'Find more SMS deals in the UK': {
    origin: 'mcp', createdAt: '2026-11-30T11:18:00Z', recapAvailable: true,
    notes: 'Find three UK SMS partners to replace the Ostra volume we lose in January. Done when each has had a first call and rates are in the deal sheet.',
    sources: [{ kind: 'link', label: 'docs.google.com', url: 'https://docs.google.com/spreadsheets/d/sms-deals' }],
    links: [{ provider: 'link', label: 'UK SMS deal sheet', url: 'https://docs.google.com/spreadsheets/d/sms-deals' }],
    people: [{ role: 'requester', name: 'Dana Levi', detail: null }, { role: 'assignee', name: 'Dana Levi', detail: null }],
  },
  'Onboard TrafficKnights brands onto the platform': {
    origin: 'app', createdBy: 'Oren Shalev', createdAt: '2026-11-29T07:40:00Z', notes: 'Add their four brands and the tracking links. Their account manager is waiting.',
    people: [{ role: 'requester', name: 'Oren Shalev', detail: null }, { role: 'assignee', name: 'Dana Levi', detail: null }],
    // Two coding agents on it: the API side still going, the web side done and waiting for Dana's review.
    agents: [
      { id: 'ag1', repo: 'acme/platform-api', branch: 'trafficknights-brands', thread: 'acme/platform-api#212', client: 'Claude Code', state: 'working',
        startedAt: shift(MOCK_NOW, -50), lastSeenAt: shift(MOCK_NOW, -3), finishedAt: null, summary: null, pullRequestUrl: null },
      { id: 'ag2', repo: 'acme/platform-web', branch: 'trafficknights-brands', thread: 'acme/platform-web#88', client: 'Claude Code', state: 'finished',
        startedAt: shift(MOCK_NOW, -90), lastSeenAt: shift(MOCK_NOW, -20), finishedAt: shift(MOCK_NOW, -20),
        summary: 'Brand picker lists the four TrafficKnights brands; tracking links shown per brand.', pullRequestUrl: 'https://github.com/acme/platform-web/pull/91' },
    ],
  },
}

export function panel(id: string): TaskPanel | null {
  const blocks = personPlan.week.days.flatMap((d) => d.blocks).filter((b) => b.task?.id === id)
  const first = blocks[0] ?? agentTask(id)
  if (!first) return null
  const t = first.task!
  const at = (iso: string, minutes: number) => new Date(new Date(iso).getTime() + minutes * 60_000).toISOString()
  return {
    id, title: t.title, notes: null, status: 'open', timeClass: t.timeClass, horizon: t.horizon, rank: t.rank, tags: t.tags, sources: t.sources,
    trigger: null, policy: null, targetAt: t.targetAt, deadlineAt: t.deadlineAt, windowEnd: t.deadlineAt, commitment: null,
    effortSeconds: t.effortSeconds, managerEffortSeconds: null, hintEffortSeconds: null, effectiveEffortSeconds: t.effortSeconds ?? 900,
    remainingMinutes: Math.round((t.effortSeconds ?? 900) / 60), minBlockMinutes: 15, splittable: false, context: t.context,
    planned: blocks.map((b) => ({ start: b.start, end: b.end })),
    why: { rule: 'rank', lastKind: 'scheduled', causeTitle: null, pushed: [] },
    history: [
      { kind: 'created', at: at(MOCK_NOW, -24 * 60), actor: 'Dana Levi', byMe: true, changed: [], reasonCode: null, reason: null, causeTitle: null, after: [] },
      { kind: 'scheduled', at: at(MOCK_NOW, -24 * 60), actor: null, byMe: false, changed: [], reasonCode: null, reason: null, causeTitle: null, after: [{ start: first.start, end: first.end }] },
      { kind: 'moved', at: at(MOCK_NOW, -40), actor: null, byMe: false, changed: [], reasonCode: null, reason: null, causeTitle: null, after: [{ start: first.start, end: first.end }] },
    ],
    startedAt: null, mine: true, canEdit: true, recapAvailable: false, client: null, links: [], people: [{ role: 'assignee', name: 'Dana Levi', detail: null }],
    detailsAvailable: false, waiting: false, canDismiss: false, origin: 'app', createdAt: at(MOCK_NOW, -24 * 60), createdBy: null,
    ...extra[t.title],
  } as TaskPanel
}

/** A task an agent works on that has no room in the plan this week: a block-shaped stand-in, with no time planned. */
function agentTask(id: string) {
  const runs = agentRuns.filter((r) => r.taskId === id)
  if (!runs.length) return null
  extra[runs[0]!.taskTitle] ??= { agents: runs.map(({ heard: _, ...r }) => r), planned: [] }
  return {
    start: MOCK_NOW, end: MOCK_NOW,
    task: { id, title: runs[0]!.taskTitle, timeClass: 'flexible', horizon: 'thisWeek', rank: 40, tags: [], sources: [], targetAt: null, deadlineAt: null, effortSeconds: 7200, context: null },
  } as unknown as (typeof personPlan.week.days)[number]['blocks'][number]
}
