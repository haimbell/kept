import type { DayView, Span } from '../api/plan'

export interface MoveSlot {
  start: string
  /** How long the block will be there: the work left, or less if the slot is shorter. */
  minutes: number
  /** Ends by the window's end (or there is no window): no reason needed. */
  insideWindow: boolean
}

const MINUTE = 60_000
const roundUp = (ms: number, step = 5) => Math.ceil(ms / (step * MINUTE)) * step * MINUTE

/**
 * Where a task could move to: the free slots from now on (in the days given) that fit its minimum block, earliest
 * first, each marked inside or past the window. The caller adds them to a picker; the server re-checks the rule.
 */
export function moveSlots(
  days: DayView[],
  opts: { now: string; minutes: number; minBlockMinutes: number; windowEnd: string | null; limit?: number; exclude?: Span[] },
): MoveSlot[] {
  const now = roundUp(Date.parse(opts.now))
  const need = Math.max(1, Math.min(opts.minutes, opts.minBlockMinutes))
  const windowEnd = opts.windowEnd ? Date.parse(opts.windowEnd) : null
  const excluded = (start: number) => (opts.exclude ?? []).some((s) => Date.parse(s.start) <= start && start < Date.parse(s.end))
  const slots: MoveSlot[] = []
  for (const span of days.flatMap((d) => d.free).sort((a, b) => Date.parse(a.start) - Date.parse(b.start))) {
    const start = Math.max(roundUp(Date.parse(span.start)), now)
    const length = Math.floor((Date.parse(span.end) - start) / MINUTE)
    if (length < need || excluded(start)) continue
    const minutes = Math.min(opts.minutes, length)
    slots.push({ start: new Date(start).toISOString(), minutes, insideWindow: windowEnd === null || start + minutes * MINUTE <= windowEnd })
    if (slots.length >= (opts.limit ?? 8)) break
  }
  return slots
}

/** "Mon 7 Dec, 10:00" in the person's zone and language. */
export function formatSlot(instant: string, timeZone: string, locale: string): string {
  return new Intl.DateTimeFormat(locale, { timeZone, weekday: 'short', day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit', hourCycle: 'h23' }).format(new Date(instant))
}

/** A datetime-local input's value ("2026-12-07T10:00") as an instant, read in the given time zone. */
export function fromLocalInput(value: string, timeZone: string): string {
  const [date, time] = value.split('T')
  const guess = Date.parse(`${date}T${time}:00Z`)
  // The zone's offset at that moment: format the guess back in the zone and compare.
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
    .formatToParts(new Date(guess))
  const get = (type: string) => parts.find((p) => p.type === type)?.value ?? '00'
  const asZone = Date.parse(`${get('year')}-${get('month')}-${get('day')}T${get('hour')}:${get('minute')}:00Z`)
  return new Date(guess - (asZone - guess)).toISOString()
}

/** An instant as a datetime-local value ("2026-12-07T10:00") in the given time zone; the inverse of fromLocalInput. */
export function toLocalInput(instant: string, timeZone: string): string {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
    .formatToParts(new Date(instant))
  const get = (type: string) => parts.find((p) => p.type === type)?.value ?? '00'
  return `${get('year')}-${get('month')}-${get('day')}T${get('hour')}:${get('minute')}`
}
