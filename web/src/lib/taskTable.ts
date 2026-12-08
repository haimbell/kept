import type { TaskRow } from '../api/tasks'
import { todayIn } from './time'

/**
 * The All work table (issue #145; design: TasksTable): your tasks by status, filtered, searched and sorted in the page.
 * A window onto the work, not a tracker: order on the plan and every change stay in the task card.
 */

/** What the status column says: the task's own status, or what your agent is doing on an open one. */
export type RowStatus = 'open' | 'running' | 'review' | 'waiting' | 'done' | 'dropped'

/** Running now while an agent works on it; Your review once it finished on a task that's still open. */
export function rowStatus(r: TaskRow): RowStatus {
  if (r.status === 'open' && r.agent?.state === 'working') return 'running'
  if (r.status === 'open' && r.agent?.state === 'finished') return 'review'
  return r.status
}

export type DueBucket = 'overdue' | 'today' | 'week' | 'later' | 'none'

/** When it's due, from now: overdue only while it's still to do; "week" is the next 7 days after today. */
export function dueBucket(r: TaskRow, now: Date, timeZone: string): DueBucket {
  if (!r.deadlineAt) return 'none'
  const closed = r.status === 'done' || r.status === 'dropped'
  if (!closed && Date.parse(r.deadlineAt) < now.getTime()) return 'overdue'
  const due = todayIn(timeZone, new Date(r.deadlineAt))
  const today = todayIn(timeZone, now)
  if (due === today) return 'today'
  const days = (Date.parse(`${due}T00:00:00Z`) - Date.parse(`${today}T00:00:00Z`)) / 86_400_000
  return days > 0 && days <= 7 ? 'week' : 'later'
}

/** The source the row is filed under: its first chip's kind, or "kept" for work added in Kept with none. */
export function sourceKind(r: TaskRow): string {
  return r.sources[0]?.kind ?? 'kept'
}

export type StatusFilter = 'notDone' | 'open' | 'waiting' | 'agents' | 'done' | 'dropped' | 'all'
export type DueFilter = 'any' | 'overdue' | 'today' | 'week'

export interface Filters {
  status: StatusFilter
  due: DueFilter
  /** A source kind ("email", "github", "kept"…) or "any". */
  source: string
  agentOnly: boolean
  q: string
}

/** The shipped saved filters, first the default. */
export const presets = {
  open: { status: 'notDone', due: 'any', source: 'any', agentOnly: false, q: '' },
  overdue: { status: 'notDone', due: 'overdue', source: 'any', agentOnly: false, q: '' },
  waiting: { status: 'waiting', due: 'any', source: 'any', agentOnly: false, q: '' },
  agents: { status: 'agents', due: 'any', source: 'any', agentOnly: false, q: '' },
} satisfies Record<string, Filters>

export type Preset = keyof typeof presets
export const presetNames = Object.keys(presets) as Preset[]

/** The preset these filters are exactly, if any. */
export function presetOf(f: Filters): Preset | null {
  return presetNames.find((p) => {
    const x: Filters = presets[p]
    return x.status === f.status && x.due === f.due && x.source === f.source && x.agentOnly === f.agentOnly && x.q === f.q.trim()
  }) ?? null
}

function inStatus(s: RowStatus, f: StatusFilter): boolean {
  switch (f) {
    case 'all': return true
    case 'notDone': return s !== 'done' && s !== 'dropped'
    case 'open': return s === 'open'
    case 'agents': return s === 'running' || s === 'review'
    default: return s === f
  }
}

function inDue(b: DueBucket, f: DueFilter): boolean {
  if (f === 'any') return true
  if (f === 'week') return b === 'overdue' || b === 'today' || b === 'week'
  return b === f
}

/** The words a search matches: the title, every source's label (ticket numbers, the person who gave it) and whose it is. */
function haystack(r: TaskRow): string {
  return [r.title, r.owner.name, ...r.sources.map((s) => s.label ?? ''), r.activity.name ?? ''].join(' ').toLocaleLowerCase()
}

export function matches(r: TaskRow, f: Filters, now: Date, timeZone: string): boolean {
  const words = f.q.trim().toLocaleLowerCase().split(/\s+/).filter(Boolean)
  const text = words.length ? haystack(r) : ''
  return inStatus(rowStatus(r), f.status)
    && inDue(dueBucket(r, now, timeZone), f.due)
    && (f.source === 'any' || sourceKind(r) === f.source)
    && (!f.agentOnly || r.agent !== null)
    && words.every((w) => text.includes(w))
}

export type SortKey = 'title' | 'owner' | 'status' | 'on' | 'planned' | 'due' | 'source' | 'activity'
export interface Sort { key: SortKey; dir: 1 | -1 }
export const defaultSort: Sort = { key: 'due', dir: 1 }

const statusOrder: RowStatus[] = ['running', 'review', 'open', 'waiting', 'done', 'dropped']

/** A row's sort value; null sorts last whichever way. Activity sorts newest first when ascending: what moved last on top. */
function sortValue(r: TaskRow, key: SortKey): string | number | null {
  switch (key) {
    case 'title': return r.title.toLocaleLowerCase()
    case 'owner': return r.owner.name.toLocaleLowerCase()
    case 'status': return statusOrder.indexOf(rowStatus(r))
    case 'on': return r.agent ? 0 : 1
    case 'planned': return r.plannedAt ? Date.parse(r.plannedAt) : null
    case 'due': return r.deadlineAt ? Date.parse(r.deadlineAt) : null
    case 'source': return sourceKind(r)
    case 'activity': return -Date.parse(r.activity.at)
  }
}

export function sortRows(rows: TaskRow[], sort: Sort): TaskRow[] {
  return [...rows].sort((a, b) => {
    const x = sortValue(a, sort.key)
    const y = sortValue(b, sort.key)
    if (x === y) return a.title.localeCompare(b.title)
    if (x === null) return 1
    if (y === null) return -1
    return (x < y ? -1 : 1) * sort.dir
  })
}

/** Click a column: sort by it ascending, or flip it when it already is. */
export function nextSort(current: Sort, key: SortKey): Sort {
  return current.key === key ? { key, dir: current.dir === 1 ? -1 : 1 } : { key, dir: 1 }
}

/** The rows shown: filtered, then sorted. */
export function shownRows(rows: TaskRow[], f: Filters, sort: Sort, now: Date, timeZone: string): TaskRow[] {
  return sortRows(rows.filter((r) => matches(r, f, now, timeZone)), sort)
}

/** How many rows each saved filter would show, for its count. */
export function presetCounts(rows: TaskRow[], now: Date, timeZone: string): Record<Preset, number> {
  return Object.fromEntries(presetNames.map((p) => [p, rows.filter((r) => matches(r, presets[p], now, timeZone)).length])) as Record<Preset, number>
}
