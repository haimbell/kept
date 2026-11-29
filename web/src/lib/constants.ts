import type { Weekday } from '../api/member'

type T = (key: string, values?: Record<string, unknown>) => string

const workingWeek: Weekday[] = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday']
const dayIndex: Record<Weekday, number> = { sunday: 0, monday: 1, tuesday: 2, wednesday: 3, thursday: 4, friday: 5, saturday: 6 }

// 2026-11-29 is a Sunday: format weekday names from it.
export const dayName = (d: Weekday, locale: string, style: 'short' | 'long' = 'short') =>
  new Intl.DateTimeFormat(locale, { weekday: style, timeZone: 'UTC' }).format(new Date(Date.UTC(2026, 10, 29 + dayIndex[d])))
export const hhmm = (s: string) => s.slice(0, 5)
const minutesOf = (s: string) => Number(s.slice(0, 2)) * 60 + Number(s.slice(3, 5))

/** "Every working day", "Every day", "Tuesdays", or the days listed. */
export function daysText(days: Weekday[], t: T, locale: string) {
  if (days.length === 5 && workingWeek.every((d) => days.includes(d))) return t('constants.everyWorkingDay')
  if (days.length === 7) return t('constants.everyDay')
  if (days.length === 1) return t('constants.weekly', { day: dayName(days[0]!, locale, 'long') })
  return new Intl.ListFormat(locale, { style: 'long', type: 'conjunction' }).format(days.map((d) => dayName(d, locale)))
}

/** "1 hr 15 min", in the locale's short units. */
export function duration(m: number, locale: string) {
  const unit = (v: number, u: 'hour' | 'minute') => new Intl.NumberFormat(locale, { style: 'unit', unit: u, unitDisplay: 'short' }).format(v)
  return m < 60 ? unit(m, 'minute') : m % 60 === 0 ? unit(m / 60, 'hour') : `${unit(Math.floor(m / 60), 'hour')} ${unit(m % 60, 'minute')}`
}

/** "about 45 min", "15:30–16:15" (a fixed time), or "about 45 min, somewhere between 12:00 and 14:00". */
export function roomText(c: { durationMinutes: number; windowStart: string | null; windowEnd: string | null }, t: T, locale: string) {
  const about = t('constants.about', { duration: duration(c.durationMinutes, locale) })
  if (!c.windowStart || !c.windowEnd) return about
  if (minutesOf(c.windowEnd) - minutesOf(c.windowStart) === c.durationMinutes) return `${hhmm(c.windowStart)}–${hhmm(c.windowEnd)}`
  return t('constants.between', { about, from: hhmm(c.windowStart), to: hhmm(c.windowEnd) })
}
