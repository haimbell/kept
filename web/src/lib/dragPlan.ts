import type { ConstantFields, ConstantView } from '../api/member'
import type { ReplanSummary } from '../api/plan'

/** Drags snap to quarter hours. */
export const SNAP_MINUTES = 15
/** The shortest a drag can make a block. */
export const MIN_DRAG_MINUTES = 15

export type DragMode = 'move' | 'resize'

/** Rounds to the nearest step (15 minutes by default). */
export const snap = (minutes: number, step = SNAP_MINUTES) => Math.round(minutes / step) * step

/** The minute of the day under a pointer: the grid's top edge is `fromHour`, drawn at `pxPerMinute`. */
export function minutesAt(clientY: number, gridTop: number, fromHour: number, pxPerMinute: number): number {
  return fromHour * 60 + (clientY - gridTop) / pxPerMinute
}

/** Where the dragged block lands, in minutes from its day's midnight. */
export interface Span {
  start: number
  end: number
}

/**
 * The new span for a drag. Move: the block follows the pointer by as much as the pointer moved since it was grabbed,
 * its start snapped to the grid, kept whole inside [min, max]. Resize: the end follows the pointer, snapped, never
 * shorter than MIN_DRAG_MINUTES and never past max.
 */
export function dragSpan(mode: DragMode, from: Span, grabMinute: number, pointerMinute: number, limits: { min: number; max: number }): Span {
  const delta = pointerMinute - grabMinute
  const length = from.end - from.start
  if (mode === 'move') {
    const lowest = Math.ceil(limits.min / SNAP_MINUTES) * SNAP_MINUTES
    const highest = Math.max(lowest, Math.floor((limits.max - length) / SNAP_MINUTES) * SNAP_MINUTES)
    const start = Math.min(highest, Math.max(lowest, snap(from.start + delta)))
    return { start, end: start + length }
  }
  const end = Math.min(limits.max, Math.max(from.start + MIN_DRAG_MINUTES, snap(from.end + delta)))
  return { start: from.start, end }
}

/**
 * Which column (day) is under the pointer, from the columns' on-screen edges. It reads positions, not order, so it is
 * the same in right-to-left layouts, where Monday is the rightmost column. Outside every column: the nearest one.
 */
export function columnAt(clientX: number, columns: { left: number; right: number }[]): number {
  if (columns.length === 0) return -1
  const inside = columns.findIndex((c) => clientX >= c.left && clientX < c.right)
  if (inside >= 0) return inside
  let best = 0
  let bestDistance = Infinity
  columns.forEach((c, i) => {
    const d = clientX < c.left ? c.left - clientX : clientX - c.right
    if (d < bestDistance) [best, bestDistance] = [i, d]
  })
  return best
}

/** An instant that many minutes after the day's midnight. */
export const instantAt = (dayStart: string, minutes: number) => new Date(Date.parse(dayStart) + minutes * 60_000).toISOString()

/** "13:30" for minutes from midnight. */
export function hm(minutes: number): string {
  const m = ((Math.round(minutes) % 1440) + 1440) % 1440
  return `${String(Math.floor(m / 60)).padStart(2, '0')}:${String(m % 60).padStart(2, '0')}`
}

/** Minutes from midnight for "13:30" or "13:30:00"; null when it isn't a time. */
export function parseHm(value: string): number | null {
  const match = /^(\d{1,2}):(\d{2})(?::\d{2})?$/.exec(value.trim())
  if (!match) return null
  const h = Number(match[1])
  const m = Number(match[2])
  return h < 24 && m < 60 ? h * 60 + m : null
}

/**
 * The constant's own fields for "Every day": a move puts it at that time every day (a fixed window as long as the
 * room); a resize keeps its window and changes only how much room it keeps, stretching the window if it got too short.
 */
export function everyDayFields(c: ConstantView, mode: DragMode, start: number, minutes: number): ConstantFields {
  const base: ConstantFields = { name: c.name, days: c.days, durationMinutes: minutes, windowStart: c.windowStart, windowEnd: c.windowEnd, managerSees: c.managerSees }
  const end = Math.min(24 * 60 - 1, start + minutes)
  if (mode === 'move') return { ...base, windowStart: `${hm(start)}:00`, windowEnd: `${hm(end)}:00` }
  const ws = c.windowStart ? parseHm(c.windowStart) : null
  const we = c.windowEnd ? parseHm(c.windowEnd) : null
  if (ws !== null && we !== null && we - ws < minutes) return { ...base, windowEnd: `${hm(Math.min(24 * 60 - 1, ws + minutes))}:00` }
  return base
}

type T = (key: string, values?: Record<string, unknown>, plural?: number) => string

/** What "Replan week" did, in a sentence: the moves, or why nothing changed. */
export function replanMessage(s: ReplanSummary, t: T): string {
  if (s.openTasks === 0 && s.recurring === 0) return t('week.replanNothingToPlace')
  const pinned = s.pinned > 0 ? t('week.replanPinned', { n: s.pinned }, s.pinned) : null
  if (s.moved + s.placed + s.didNotFit === 0) return [t('week.replanNoChange'), pinned].filter(Boolean).join(' ')
  const parts: string[] = []
  if (s.moved > 0) parts.push(t('week.replanMoved', { n: s.moved }, s.moved))
  if (s.placed > 0) parts.push(t('week.replanPlaced', { n: s.placed }, s.placed))
  if (s.didNotFit > 0) parts.push(t('week.replanDidNotFit', { n: s.didNotFit }, s.didNotFit))
  return [parts.join(' · '), pinned].filter(Boolean).join('. ')
}
