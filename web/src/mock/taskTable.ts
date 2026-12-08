import type { TaskRow, TaskRowActivity } from '../api/tasks'
import { agentRuns } from './agents'
import { cleanup } from './cleanup'
import { BRENDON as BRENDON_ID, DANA, MOCK_NOW } from './org'
import { people, teams } from './people'
import { personPlan } from './person'

/**
 * Dana's All work table (GET /api/tasks/table) on Tuesday 1 December at 10:30 (MOCK_NOW): every task on her sample week,
 * when it's next planned; her agents' tasks (some not on the plan); the morning cleanup's overdue work; a meeting action
 * item she hasn't accepted; work waiting on clients; and what she closed lately. As many short tasks as the beta has.
 */
const minutes = (n: number) => new Date(Date.parse(MOCK_NOW) + n * 60_000).toISOString()
const act = (at: string, kind: string, by: TaskRowActivity['by'] = 'you', name: string | null = null): TaskRowActivity => ({ at, kind, by, name })
const base = { owner: { id: DANA, name: 'Dana Levi' }, timeClass: 'flexible', horizon: 'thisWeek', targetAt: null, waitingUntil: null, awaitingReply: false, agent: null, completedAt: null } as const

const blocks = personPlan.week.days.flatMap((d) => d.blocks).filter((b) => b.task)
const byTitle = new Map(blocks.map((b) => [b.task!.title, b.task!.id]))
/** An agent's task id as Today has it: the planned task with that title, else its own. */
const taskOf = (title: string, id: string) => byTitle.get(title) ?? id

function latestRun(taskId: string) {
  const runs = agentRuns.filter((r) => taskOf(r.taskTitle, r.taskId) === taskId).sort((a, b) => b.lastSeenAt.localeCompare(a.lastSeenAt))
  const r = runs[0]
  return r ? { state: r.state, client: r.client, repo: r.repo, lastSeenAt: r.lastSeenAt, finishedAt: r.finishedAt, pullRequestUrl: r.pullRequestUrl } : null
}

const planned: TaskRow[] = [...new Map(blocks.map((b) => [b.task!.id, b])).values()].map((b, i) => {
  const t = b.task!
  const next = blocks.filter((x) => x.task!.id === t.id && x.end > MOCK_NOW).map((x) => x.start).sort()[0] ?? null
  const agent = latestRun(t.id)
  const from = t.sources.find((s) => s.kind === 'person')?.label ?? null
  const activity = agent ? act(agent.finishedAt ?? agent.lastSeenAt, 'agent', 'agent', agent.client)
    : from ? act(minutes(-26 * 60 - i * 7), 'created', 'person', from)
    : [act(minutes(-45 - i * 3), 'updated'), act(minutes(-22 * 60 - i * 11), 'created'), act(minutes(-3 * 24 * 60), 'reprioritised')][i % 3]!
  return { ...base, id: t.id, title: t.title, status: 'open', timeClass: t.timeClass, horizon: t.horizon, deadlineAt: t.deadlineAt, targetAt: t.targetAt,
    sources: t.sources, plannedAt: next, agent, activity, createdAt: minutes(-3 * 24 * 60) }
})

/** Agents' tasks with no room on the plan this week. */
const agentsOnly: TaskRow[] = [...new Set(agentRuns.map((r) => taskOf(r.taskTitle, r.taskId)))]
  .filter((id) => !planned.some((r) => r.id === id))
  .map((id) => {
    const r = agentRuns.find((x) => taskOf(x.taskTitle, x.taskId) === id)!
    const agent = latestRun(id)!
    return { ...base, id, title: r.taskTitle, status: 'open', deadlineAt: null, plannedAt: null, agent,
      sources: [{ kind: 'github', label: r.thread?.split('/')[1] ?? null, url: `https://github.com/${r.thread?.replace('#', '/issues/')}` }],
      activity: act(agent.finishedAt ?? agent.lastSeenAt, 'agent', 'agent', agent.client), createdAt: r.startedAt }
  })

/** The morning cleanup's work: past its deadline and off the plan. */
const overdue: TaskRow[] = cleanup.tasks.filter((t) => t.deadlineAt).map((t) => ({
  ...base, id: t.id, title: t.title, status: 'open', timeClass: 'deadlineBound', deadlineAt: t.deadlineAt, plannedAt: null,
  sources: t.source ? [{ kind: t.source.provider, label: t.source.title, url: t.source.url }] : [],
  activity: act(new Date(Date.parse(t.deadlineAt!) + 60 * 60_000).toISOString(), 'missed', 'kept'), createdAt: t.deadlineAt!,
}))

const others: TaskRow[] = [
  { ...base, id: '01a22bdf-0000-7000-8000-00000000f1f1', title: 'Check SSO pricing', status: 'open', deadlineAt: null, plannedAt: '2026-12-01T13:00:00Z', awaitingReply: true,
    sources: [{ kind: 'fireflies', label: 'Routy + Blexr Weekly Catch-up', url: null }], activity: act(minutes(-95), 'created', 'person', 'Fireflies'), createdAt: minutes(-95) },
  { ...base, id: 'tt-s1', title: 'Reply to Abby on R2D Partners deal terms for 96 Leads', status: 'open', deadlineAt: '2026-12-06T15:00:00Z', plannedAt: '2026-12-01T13:40:00Z',
    sources: [{ kind: 'slack', label: 'Hey @Dana @Brendon quick question regarding R2D Partners (Quints) for 96 Leads. Their upstream deal is $240 CPA with a 30-day window, can we match it?', url: 'https://slack.com/archives/3' }],
    activity: act(minutes(-3 * 60), 'created', 'person', 'Abby'), createdAt: minutes(-3 * 60) },
  { ...base, id: 'tt-w1', title: 'Ostra: new postback URL for the January campaign', status: 'waiting', deadlineAt: '2026-12-04T15:00:00Z', plannedAt: null,
    waitingUntil: '2026-12-03T07:00:00Z', sources: [{ kind: 'gmail', label: null, url: 'https://mail.google.com/mail/u/0/#inbox/7' }],
    activity: act(minutes(-20 * 60), 'waiting'), createdAt: minutes(-4 * 24 * 60) },
  { ...base, id: 'tt-w2', title: 'Ticket #5755 · Netrefer asks for a CPA breakdown', status: 'waiting', deadlineAt: null, plannedAt: null,
    sources: [{ kind: 'twenty', label: '#5755', url: 'https://crm.example/tickets/5755' }], activity: act(minutes(-2 * 24 * 60), 'waiting'), createdAt: minutes(-6 * 24 * 60) },
  { ...base, id: 'tt-d1', title: 'Reply to Lior about the UK SMS rates', status: 'done', deadlineAt: '2026-12-01T10:00:00Z', plannedAt: null, completedAt: minutes(-40),
    sources: [{ kind: 'slack', label: null, url: 'https://slack.com/archives/2' }], activity: act(minutes(-40), 'completed'), createdAt: minutes(-28 * 60) },
  { ...base, id: 'tt-d2', title: 'Ticket #5702 · Blexr report missing November', status: 'done', deadlineAt: '2026-11-30T15:00:00Z', plannedAt: null, completedAt: minutes(-21 * 60),
    sources: [{ kind: 'twenty', label: '#5702', url: 'https://crm.example/tickets/5702' }], activity: act(minutes(-21 * 60), 'completed'), createdAt: minutes(-3 * 24 * 60) },
  { ...base, id: 'tt-d3', title: 'Call Cipher Ads to set a meeting about Q1', status: 'done', deadlineAt: null, plannedAt: null, completedAt: minutes(-2 * 24 * 60),
    sources: [], activity: act(minutes(-2 * 24 * 60), 'completed'), createdAt: minutes(-5 * 24 * 60) },
  { ...base, id: 'tt-x1', title: 'Old tracking links cheat sheet', status: 'dropped', deadlineAt: null, plannedAt: null,
    sources: [{ kind: 'confluence', label: 'Tracking links v1', url: 'https://halden.atlassian.net/wiki/0' }], activity: act(minutes(-5 * 24 * 60), 'dropped'), createdAt: minutes(-20 * 24 * 60) },
]

export const taskTable: TaskRow[] = [...planned, ...agentsOnly, ...overdue, ...others]

/** Her teams' work (?who=): a few tasks each for the people she sees as a manager, some late, waiting or with an agent. */
const of = (id: string) => ({ id, name: people.find((p) => p.id === id)!.name })
const team = (o: string, id: string, title: string, over: Partial<TaskRow>): TaskRow => ({
  ...base, owner: of(o), id, title, status: 'open', deadlineAt: null, plannedAt: null, sources: [],
  activity: act(minutes(-5 * 60), 'updated', 'person', of(o).name), createdAt: minutes(-3 * 24 * 60), ...over,
})
export const teamRows: TaskRow[] = [
  team('p-maya', 'tm-1', 'Ticket #5755 · Netrefer asks for a CPA breakdown', { deadlineAt: minutes(-22 * 60),
    sources: [{ kind: 'twenty', label: '#5755', url: 'https://crm.example/tickets/5755' }] }),
  team('p-maya', 'tm-2', 'Blexr report missing November', { status: 'waiting', deadlineAt: minutes(-30), waitingUntil: minutes(2 * 24 * 60),
    sources: [{ kind: 'twenty', label: '#5702', url: 'https://crm.example/tickets/5702' }] }),
  team(BRENDON_ID, 'tm-3', 'Send the Q4 deal sheet to Netrefer', { deadlineAt: minutes(-25 * 60),
    sources: [{ kind: 'gmail', label: 'Re: Q4 deal sheet', url: 'https://mail.google.com/mail/u/0/#inbox/9' }] }),
  team(BRENDON_ID, 'tm-4', 'Follow up on new lead · Lumen Labs', { plannedAt: minutes(26 * 60), sources: [{ kind: 'twenty', label: null, url: null }] }),
  team('p-tom', 'tm-5', 'Fix SSO redirect for Blexr', { deadlineAt: minutes(-17 * 60),
    agent: { state: 'finished', client: 'Claude Code', repo: 'halden/platform-web', lastSeenAt: minutes(-50), finishedAt: minutes(-50), pullRequestUrl: 'https://github.com/halden/platform-web/pull/91' },
    sources: [{ kind: 'github', label: 'platform-web#84', url: 'https://github.com/halden/platform-web/issues/84' }],
    activity: act(minutes(-50), 'agent', 'agent', 'Claude Code') }),
  team('p-tom', 'tm-6', 'Audit export for Halden & Co', { deadlineAt: minutes(5 * 60), plannedAt: minutes(24 * 60), awaitingReply: true,
    sources: [{ kind: 'person', label: 'Dana Levi', url: null }], activity: act(minutes(-90), 'created', 'you') }),
  team('p-noa', 'tm-7', 'Rate-limit the affiliate postback endpoint', { deadlineAt: minutes(3 * 24 * 60), plannedAt: minutes(23 * 60),
    agent: { state: 'working', client: 'Claude Code', repo: 'halden/platform-api', lastSeenAt: minutes(-3), finishedAt: null, pullRequestUrl: null },
    sources: [{ kind: 'github', label: 'platform-api#219', url: 'https://github.com/halden/platform-api/issues/219' }],
    activity: act(minutes(-3), 'agent', 'agent', 'Claude Code') }),
  team('p-sam', 'tm-8', 'Ticket #5741 · Wrong currency on the Blexr report', { deadlineAt: minutes(-2 * 24 * 60),
    sources: [{ kind: 'twenty', label: '#5741', url: 'https://crm.example/tickets/5741' }] }),
  team('p-sam', 'tm-9', 'Ostra: new postback URL for January', { status: 'waiting', deadlineAt: minutes(3 * 24 * 60), waitingUntil: minutes(2 * 24 * 60),
    sources: [{ kind: 'slack', label: '#support', url: 'https://slack.com/archives/5' }] }),
  team('p-lior', 'tm-10', 'Reply to Animi on #5624 about cloaked links', { plannedAt: minutes(4 * 60),
    sources: [{ kind: 'twenty', label: '#5624', url: 'https://crm.example/tickets/5624' }] }),
  team('p-lior', 'tm-11', 'Update the payout FAQ', { status: 'done', completedAt: minutes(-6 * 60), activity: act(minutes(-6 * 60), 'completed', 'person', 'Lior Ben-David') }),
]

/** GET /api/tasks/table?who=: her own work, everyone she manages ("all": she's an admin), a team, or one person. */
export function tableFor(who: string | null): TaskRow[] {
  if (!who || who === 'me') return taskTable
  const t = teams.find((x) => x.id === who)
  const ids = who === 'all' ? people.map((p) => p.id).filter((id) => id !== DANA) : t ? t.members.map((m) => m.id) : [who]
  return [...(t && ids.includes(DANA) ? taskTable : []), ...teamRows.filter((r) => ids.includes(r.owner.id))]
}
