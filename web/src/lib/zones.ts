import { formatMinutes } from './time'

/** A time zone's offset from UTC at an instant, in minutes (Malta in December: 60, New York: -300). */
export function offsetMinutes(timeZone: string, at: Date = new Date()): number {
  const name = new Intl.DateTimeFormat('en-US', { timeZone, timeZoneName: 'longOffset' }).formatToParts(at).find((p) => p.type === 'timeZoneName')?.value ?? ''
  const m = /GMT([+-])(\d{1,2}):?(\d{2})?/.exec(name)
  if (!m) return 0
  const minutes = Number(m[2]) * 60 + Number(m[3] ?? 0)
  return m[1] === '-' ? -minutes : minutes
}

/**
 * How far their clock is ahead of yours at an instant, in minutes; negative when behind. Worked out per instant: Israel
 * and Malta change clocks on different dates, so the gap between them is not the same all year.
 */
export const gapMinutes = (theirs: string, yours: string, at: Date = new Date()) => offsetMinutes(theirs, at) - offsetMinutes(yours, at)

/** A wall-clock time ("09:00" or "09:00:00") moved by some minutes, around midnight if need be: "10:00". */
export function shiftClock(hhmm: string, minutes: number): string {
  const [h, m] = hhmm.split(':').map(Number)
  const total = ((((h ?? 0) * 60 + (m ?? 0) + minutes) % 1440) + 1440) % 1440
  return `${String(Math.floor(total / 60)).padStart(2, '0')}:${String(total % 60).padStart(2, '0')}`
}

/** Their working periods on your clock: their 9:00 is your 10:00 when they're an hour behind. Days stay theirs. */
export const periodsOnYourClock = <P extends { start: string; end: string }>(periods: P[], gap: number): P[] =>
  periods.map((p) => ({ ...p, start: shiftClock(p.start, -gap), end: shiftClock(p.end, -gap) }))

/** "1 hr" / "5 hr 30 min": the size of a gap, without its direction. */
export const gapSize = (gap: number, locale: string) => formatMinutes(Math.abs(gap), locale)

/** A place for a time zone without a country: its city, "Asia/Ho_Chi_Minh" → "Ho Chi Minh". */
export const zoneCity = (timeZone: string) => (timeZone.split('/').pop() ?? timeZone).replace(/_/g, ' ')
