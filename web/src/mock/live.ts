import type { AgentDayRun } from '../api/agents'
import type { Block, DayView } from '../api/plan'
import type { IncomingItem } from '../api/incoming'
import type { MockAnswer } from './api'

/**
 * The world a moment later, for the live-update check (scripts/ui-check.mjs "live-*"): with the cookie kept-mock-live=1,
 * Tuesday's answers change as if the server had just pushed: a task arrived from Gmail at 13:00 and pushed "Explore new
 * content ideas" to 14:15, a new coding agent started on the payout rounding, and the Gmail message shows in Incoming.
 * The page hears about it from a `kept:live` event (lib/live.ts, mock source).
 */
export const LIVE_COOKIE = 'kept-mock-live=1'
const TUESDAY = '2026-12-01'

const arrived: Block = {
  id: 'blk-live-q4-sheet', start: '2026-12-01T11:00:00.000Z', end: '2026-12-01T11:30:00.000Z', blockType: 'focus', pinned: false, part: 1, partCount: 1, recurring: null,
  task: {
    id: 'task-live-q4-sheet', title: 'Send the Q4 deal sheet to Netrefer', timeClass: 'flexible', horizon: 'today', rank: 40, tags: ['netrefer'],
    sources: [{ kind: 'gmail', label: null, url: null }], targetAt: null, deadlineAt: '2026-12-01T15:00:00.000Z', context: null, effortSeconds: 1800, goalId: null, waiting: false,
  },
} as unknown as Block

const agent: AgentDayRun = {
  id: 'ag-live', taskId: 'task-payout-rounding', taskTitle: 'Fix payout rounding in the affiliate report', repo: 'acme/platform-api', branch: 'issue-231',
  thread: 'acme/platform-api#231', client: 'Claude Code', state: 'working', startedAt: '2026-12-01T08:26:00Z', lastSeenAt: '2026-12-01T08:30:00Z',
  finishedAt: null, summary: null, pullRequestUrl: null, taskPlanned: false, dayFrom: '2026-12-01T08:26:00Z', dayTo: '2026-12-01T08:30:00Z',
  taskOpen: true, doneInSource: null, doneSignalId: null,
}

const incoming = {
  id: 'in-live-q4', provider: 'gmail', kind: 'messageAwaitingReply', title: 'Q4 deal sheet?', snippet: 'Hi Dana, could you send over the Q4 deal sheet before our call?',
  url: null, actorName: 'Sam Price (Netrefer)', channel: null, occurredAt: '2026-12-01T08:28:00Z', receivedAt: '2026-12-01T08:29:00Z', dueAt: '2026-12-01T15:00:00Z',
  urgency: 'high', resolvedInSource: false, outcome: 'created', decidedBy: 'ai', reason: 'A client asking for the deal sheet before today\'s call; about 30 min',
  effortMinutes: 30, minBlockMinutes: null, context: null,
  work: { id: 'task-live-q4-sheet', title: 'Send the Q4 deal sheet to Netrefer', status: 'open', ownerId: null, targetAt: null, deadlineAt: '2026-12-01T15:00:00Z' },
  assignedElsewhere: false, sources: [], suggestDone: false, feedback: 'none', external: true,
} as unknown as IncomingItem

export function afterLive(cookie: string, path: string, query: URLSearchParams, found: MockAnswer): MockAnswer {
  if (!cookie.includes(LIVE_COOKIE) || found.status !== 200) return found
  const tuesday = (query.get('date') ?? TUESDAY) === TUESDAY
  if (path === '/api/day' && tuesday) {
    const day = found.body as DayView
    const moved = day.blocks.map((b) => (b.task?.title.startsWith('Find more SMS deals') ? { ...b, start: '2026-12-01T11:30:00.000Z', end: '2026-12-01T13:30:00.000Z' } : b))
      .map((b) => (b.task?.title.startsWith('Explore new content') ? { ...b, start: '2026-12-01T13:30:00.000Z', end: '2026-12-01T14:15:00.000Z' } : b))
    return { ...found, body: { ...day, blocks: [...moved, arrived], free: [{ start: '2026-12-01T14:15:00.000Z', end: '2026-12-01T15:00:00.000Z' }] } }
  }
  if (path === '/api/agent-runs' && tuesday) {
    return { ...found, body: { runs: [...(found.body as { runs: AgentDayRun[] }).runs, agent] } }
  }
  if (path === '/api/incoming') {
    const page = found.body as { items: IncomingItem[] }
    return { ...found, body: { ...page, items: [incoming, ...page.items] } }
  }
  return found
}
