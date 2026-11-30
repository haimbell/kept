import type { Weekday } from '../api/member'

export const weekdays: Weekday[] = ['sunday', 'monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday']

/** "Sunday" or "יום ראשון". 2026-11-29 is a Sunday: the names come from it. */
export const weekdayName = (d: Weekday, locale: string, style: 'short' | 'long' = 'long') =>
  new Intl.DateTimeFormat(locale, { weekday: style, timeZone: 'UTC' }).format(new Date(Date.UTC(2026, 10, 29 + weekdays.indexOf(d))))
