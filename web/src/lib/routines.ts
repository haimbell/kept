import type { Routine, RoutineCycle } from '../api/routines'

type T = (key: string, values?: Record<string, unknown>, plural?: number) => string

/** "3rd" in English; Hebrew says the plain number ("ה-3 בחודש"). */
export function ordinal(n: number, locale: string): string {
  if (locale.startsWith('he')) return String(n)
  const rule = new Intl.PluralRules('en', { type: 'ordinal' }).select(n)
  return `${n}${{ one: 'st', two: 'nd', few: 'rd' }[rule as 'one' | 'two' | 'few'] ?? 'th'}`
}

/** "Every month by the 3rd" / "Every week by Friday". Days 29–31 say they fall on a short month's last day. */
export function cadenceLine(r: Pick<Routine, 'cadence' | 'dayOfMonth' | 'weekday'>, t: T, locale: string): string {
  if (r.cadence === 'weekly') return t('routines.weeklyBy', { day: weekdayName(r.weekday ?? 'monday', locale) })
  const day = r.dayOfMonth ?? 1
  return t(day >= 29 ? 'routines.monthlyByLast' : 'routines.monthlyBy', { day: ordinal(day, locale) })
}

/** "Appears 3 days before" / "Appears on the day". */
export function leadLine(days: number, t: T): string {
  return days === 0 ? t('routines.leadOnDay') : t('routines.leadBefore', { n: days }, days)
}

const weekdayIndex = { sunday: 0, monday: 1, tuesday: 2, wednesday: 3, thursday: 4, friday: 5, saturday: 6 } as const

export function weekdayName(day: keyof typeof weekdayIndex, locale: string): string {
  // 4 January 2026 was a Sunday.
  return new Intl.DateTimeFormat(locale, { weekday: 'long', timeZone: 'UTC' }).format(new Date(Date.UTC(2026, 0, 4 + weekdayIndex[day])))
}

/** A due day ("yyyy-MM-dd") as "Fri 3 Dec". */
export function dueDate(date: string, locale: string): string {
  return new Intl.DateTimeFormat(locale, { weekday: 'short', day: 'numeric', month: 'short', timeZone: 'UTC' }).format(new Date(`${date}T00:00:00Z`))
}

/**
 * A cycle as a short chip: the month it is the cycle of ("Dec", even when the 31st moved into January), or for a weekly
 * one the day it was really due ("4 Dec"), and how it went.
 */
export function cycleChip(c: RoutineCycle, weekly: boolean, locale: string): { label: string; cls: '' | 'ok' | 'warn' } {
  const label = new Intl.DateTimeFormat(locale, weekly ? { day: 'numeric', month: 'short', timeZone: 'UTC' } : { month: 'short', timeZone: 'UTC' }).format(new Date(`${weekly ? c.due : c.cycle}T00:00:00Z`))
  return { label, cls: c.outcome === 'done' ? 'ok' : c.outcome === 'doneLate' || c.outcome === 'overdue' ? 'warn' : '' }
}

/** The 1–31 choices for a monthly due day, and 0–27 (monthly) or 0–6 (weekly) for lead days. */
export const monthDays = Array.from({ length: 31 }, (_, i) => i + 1)
export const leadChoices = (cadence: Routine['cadence']) => Array.from({ length: cadence === 'monthly' ? 28 : 7 }, (_, i) => i)
export const defaultLead = (cadence: Routine['cadence']) => (cadence === 'monthly' ? 3 : 1)
