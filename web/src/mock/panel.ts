import type { TaskPanel } from '../api/member'
import { cleanup } from './cleanup'
import { MOCK_NOW } from './org'
import { agentRuns } from './agents'
import { personPlan } from './person'
import { teamRows } from './taskTable'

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
  if (!first) return cleanupPanel(id) ?? teamPanel(id)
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

/** The card of a task in the morning cleanup: past its deadline, not on the plan, moved a few times already. */
function cleanupPanel(id: string): TaskPanel | null {
  const t = cleanup.tasks.find((x) => x.id === id)
  if (!t) return null
  const at = (iso: string, minutes: number) => new Date(new Date(iso).getTime() + minutes * 60_000).toISOString()
  const created = at(t.deadlineAt, -3 * 24 * 60)
  const entry = (kind: string, when: string, extra: object = {}) =>
    ({ kind, at: when, actor: null, byMe: false, changed: [], reasonCode: null, reason: null, causeTitle: null, after: [], ...extra })
  return {
    id, title: t.title, status: 'open', timeClass: 'deadlineBound', horizon: 'thisWeek', rank: 50, tags: [],
    notes: t.title.startsWith('Send the Q4') ? 'Netrefer asked for the Q4 sheet with the new CPA tiers before their board meeting. Check the tiers with Oren first.' : null,
    sources: t.source ? [{ kind: t.source.provider, label: t.source.title ?? '', url: t.source.url }] : [],
    trigger: null, policy: null, targetAt: null, deadlineAt: t.deadlineAt, windowEnd: t.deadlineAt, commitment: null,
    effortSeconds: 1800, managerEffortSeconds: null, hintEffortSeconds: null, effectiveEffortSeconds: 1800, remainingMinutes: 30, minBlockMinutes: 15, splittable: false,
    context: null, planned: [], why: null,
    history: [
      entry('created', created, { actor: 'Dana Levi', byMe: true }),
      entry('moved', at(t.deadlineAt, -24 * 60), { causeTitle: 'Netrefer catch-up' }),
      entry('moved', at(t.deadlineAt, 60), { reasonCode: 'other', reason: 'Support queue took the afternoon' }),
    ],
    startedAt: null, mine: true, canEdit: true, recapAvailable: false, client: null,
    links: t.source?.url ? [{ provider: t.source.provider, label: t.source.title ?? t.source.provider, url: t.source.url }] : [],
    people: [{ role: 'assignee', name: 'Dana Levi', detail: null }],
    detailsAvailable: false, waiting: false, canDismiss: true, origin: t.source ? 'connector' : 'app', createdAt: created, createdBy: null,
  } as TaskPanel
}

/** One of her people's tasks from All work's team view (#173), as a manager reads it: theirs, nothing to edit. */
function teamPanel(id: string): TaskPanel | null {
  const r = teamRows.find((x) => x.id === id)
  if (!r) return null
  return {
    id, title: r.title, notes: null, status: r.status, timeClass: r.timeClass, horizon: r.horizon, rank: 3, tags: [], sources: r.sources,
    trigger: null, policy: null, targetAt: r.targetAt, deadlineAt: r.deadlineAt, windowEnd: r.deadlineAt, commitment: null,
    effortSeconds: 3600, managerEffortSeconds: null, hintEffortSeconds: null, effectiveEffortSeconds: 3600, remainingMinutes: 60, minBlockMinutes: 15,
    splittable: false, context: null, planned: r.plannedAt ? [{ start: r.plannedAt, end: new Date(Date.parse(r.plannedAt) + 3_600_000).toISOString() }] : [],
    why: { rule: 'rank', lastKind: 'scheduled', causeTitle: null, pushed: [] },
    history: [{ kind: 'created', at: r.createdAt, actor: r.owner.name, byMe: false, changed: [], reasonCode: null, reason: null, causeTitle: null, after: [] }],
    startedAt: null, mine: false, canEdit: false, recapAvailable: false, client: null, links: [], people: [{ role: 'assignee', name: r.owner.name, detail: null }],
    detailsAvailable: false, waiting: r.status === 'waiting', canDismiss: false, origin: 'app', createdAt: r.createdAt, createdBy: null,
    agents: r.agent ? [{ id: `run-${id}`, state: r.agent.state, client: r.agent.client, repo: r.agent.repo, branch: 'fix-sso', thread: 'halden/platform-web#84',
      startedAt: r.createdAt, lastSeenAt: r.agent.lastSeenAt, finishedAt: r.agent.finishedAt, summary: 'Fixed the redirect; PR open.', pullRequestUrl: r.agent.pullRequestUrl }] : [],
  } as TaskPanel
}
