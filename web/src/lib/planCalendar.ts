import type { Block, CalendarEventView, ConstantRoom, DayView, Shoulder, Source, Span } from '../api/plan'
import { minutesFrom } from './time'

/** The design's block classes: client meeting, internal meeting, deadline-bound, focus, recurring, constant, free, shoulder, time off. */
export type CalendarVariant = 'client' | 'internal' | 'deadline' | 'focus' | 'recurring' | 'constant' | 'free' | 'shoulder' | 'off'

/** One positioned thing on the day calendar. Views map their data to these; the component only draws. */
export interface CalendarItem {
  key: string
  variant: CalendarVariant
  start: string
  end: string
  /** What it is, for the slot and for click handlers. */
  source:
    | { type: 'event'; event: CalendarEventView }
    | { type: 'block'; block: Block }
    | { type: 'constant'; constant: ConstantRoom }
    | { type: 'free'; span: Span }
    | { type: 'shoulder'; shoulder: Shoulder }
    /** Short tasks back to back drawn as one "N tasks" block (lib/managerCalendar groupBlocks). */
    | { type: 'group'; blocks: Block[] }
}

export interface CalendarOptions {
  /** Actual time: show shoulders (switches, prep, wrap-up) as their own blocks. */
  shoulders?: boolean
  /** Hide free slots (e.g. a manager's view). */
  free?: boolean
}

export function eventVariant(e: CalendarEventView): CalendarVariant {
  if (e.kind !== 'meeting') return 'off'
  return e.audience === 'client' ? 'client' : 'internal'
}

/** A block whose task waits for the person's reply: its time is only held, so it is drawn dashed ("waiting for you"). */
export const isTentative = (item: CalendarItem) => item.source.type === 'block' && !!item.source.block.task?.waiting

/** A past block of work that is done (a ticket that left "on us" in Twenty is done at the time it left): marked "done". */
export const isDone = (item: CalendarItem) => item.source.type === 'block' && !!item.source.block.task?.done

/** A /api/day response as calendar items, in drawing order. */
export function dayItems(day: DayView, options: CalendarOptions = {}): CalendarItem[] {
  const items: CalendarItem[] = [
    ...day.events.filter((e) => !e.allDay).map((event): CalendarItem => ({ key: `e:${event.id}`, variant: eventVariant(event), start: event.start, end: event.end, source: { type: 'event', event } })),
    ...day.blocks.map((block, i): CalendarItem => ({
      key: `b:${block.id ?? i}:${block.start}`,
      variant: block.blockType === 'deadline' ? 'deadline' : block.blockType === 'recurring' ? 'recurring' : 'focus',
      start: block.start,
      end: block.end,
      source: { type: 'block', block },
    })),
    ...day.constants.map((constant): CalendarItem => ({ key: `c:${constant.id}:${constant.start}`, variant: 'constant', start: constant.start, end: constant.end, source: { type: 'constant', constant } })),
  ]
  if (options.free !== false) {
    items.push(...day.free.map((span): CalendarItem => ({ key: `f:${span.start}`, variant: 'free', start: span.start, end: span.end, source: { type: 'free', span } })))
  }
  if (options.shoulders) {
    items.push(
      ...day.shoulders
        .filter((s) => Date.parse(s.end) > Date.parse(s.start))
        .map((shoulder): CalendarItem => ({ key: `s:${shoulder.kind}:${shoulder.start}`, variant: 'shoulder', start: shoulder.start, end: shoulder.end, source: { type: 'shoulder', shoulder } })),
    )
  }
  return items.sort((a, b) => Date.parse(a.start) - Date.parse(b.start) || Date.parse(a.end) - Date.parse(b.end))
}

/** The hour range to draw: working hours and every item, padded to whole hours, at least 8:00–18:00 when the day is empty. */
export function hourRange(dayStart: string, spans: Span[], fallback: [number, number] = [8, 18]): [number, number] {
  if (spans.length === 0) return fallback
  const starts = spans.map((s) => minutesFrom(dayStart, s.start))
  const ends = spans.map((s) => minutesFrom(dayStart, s.end))
  const from = Math.max(0, Math.floor(Math.min(...starts) / 60))
  const to = Math.min(24, Math.ceil(Math.max(...ends) / 60))
  return [Math.min(from, fallback[0]), Math.max(to, from + 1, fallback[1])]
}

/** The label of a source chip, as an i18n key and its values. */
export function sourceLabel(source: Source): { key: string; values: Record<string, string> } {
  switch (source.kind) {
    case 'person':
      return { key: 'calendar.source.person', values: { name: source.label ?? '' } }
    case 'jira':
    case 'github':
      return { key: `calendar.source.${source.kind}`, values: { label: source.label ?? '' } }
    case 'email':
    case 'webhook':
    case 'slack':
    case 'recurring':
    case 'calendar':
      return { key: `calendar.source.${source.kind}`, values: {} }
    default:
      return { key: 'calendar.source.link', values: {} }
  }
}
