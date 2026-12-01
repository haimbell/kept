import type { ConnectionFeed, FeedItem, FeedSkipped } from '../api/connectionFeed'
import { todayIn } from './time'

/** A row of the feed: an item that went somewhere, or one that went to no one. */
export type FeedRow = { type: 'item'; id: string; at: string; item: FeedItem } | { type: 'skipped'; id: string; at: string; skipped: FeedSkipped }

/** The feed's filters, in the order the strip shows them. */
export const feedFilters = ['all', 'planned', 'waiting', 'late', 'notPlaced', 'closed', 'ignored', 'skipped'] as const
export type FeedFilter = (typeof feedFilters)[number]

/** Whether a row belongs under a filter. Late cuts across: a planned or waiting task can be late. */
export function inFilter(row: FeedRow, filter: FeedFilter): boolean {
  if (filter === 'all') return true
  if (row.type === 'skipped') return filter === 'skipped'
  const { landing, work } = row.item
  switch (filter) {
    case 'planned': return landing === 'planned'
    case 'waiting': return landing === 'waiting'
    case 'late': return !!work?.late
    case 'notPlaced': return landing === 'notPlaced'
    case 'closed': return landing === 'done' || landing === 'dropped'
    case 'ignored': return landing === 'ignored' || landing === 'calendar' || landing === 'pending'
    default: return false
  }
}

export function rowsOf(feed: ConnectionFeed): FeedRow[] {
  return [
    ...feed.items.map((item): FeedRow => ({ type: 'item', id: item.id, at: item.occurredAt, item })),
    ...feed.skipped.map((skipped): FeedRow => ({ type: 'skipped', id: skipped.id, at: skipped.occurredAt, skipped })),
  ]
}

export function counts(rows: FeedRow[]): Record<FeedFilter, number> {
  return Object.fromEntries(feedFilters.map((f) => [f, rows.filter((r) => inFilter(r, f)).length])) as Record<FeedFilter, number>
}

/** Who a row went to: a person's id, or null for skipped rows and team items nobody owns. */
export const personOf = (row: FeedRow): string | null => (row.type === 'item' ? row.item.personId : null)

export interface FeedGroup {
  key: string
  /** A meeting's (or list's) title; null when grouped by day. Outside text. */
  title: string | null
  /** The day the group is about, YYYY-MM-DD in the viewer's zone. */
  date: string
  rows: FeedRow[]
}

const channelOf = (row: FeedRow) => (row.type === 'item' ? row.item.channel : row.skipped.channel)

/**
 * Rows grouped the way the source thinks: by meeting for Fireflies (each meeting's items together, skipped ones
 * included), by day otherwise. Newest group first; within a group, items that went to someone before skipped ones.
 */
export function groupRows(rows: FeedRow[], provider: string, timeZone: string): FeedGroup[] {
  const byMeeting = provider === 'fireflies'
  const groups = new Map<string, FeedGroup>()
  for (const row of rows) {
    const date = todayIn(timeZone, new Date(row.at))
    const title = byMeeting ? channelOf(row) : null
    const key = byMeeting ? `${date}|${title ?? ''}` : date
    const group = groups.get(key) ?? { key, title, date, rows: [] }
    group.rows.push(row)
    groups.set(key, group)
  }
  const latest = (g: FeedGroup) => g.rows.reduce((m, r) => (r.at > m ? r.at : m), '')
  for (const g of groups.values()) {
    g.rows.sort((a, b) => (a.type === b.type ? b.at.localeCompare(a.at) : a.type === 'item' ? -1 : 1))
  }
  return [...groups.values()].sort((a, b) => latest(b).localeCompare(latest(a)))
}

/** Whole days from today to an instant's day, in the viewer's zone: 0 today, 1 tomorrow, -1 yesterday. */
export function daysFrom(instant: string, timeZone: string, now: Date): number {
  const day = (d: Date) => Date.parse(`${todayIn(timeZone, d)}T00:00:00Z`)
  return Math.round((day(new Date(instant)) - day(now)) / 86_400_000)
}
