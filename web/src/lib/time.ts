/** Minutes from the start of a day (an instant at local midnight) to an instant. DST-safe, no zone maths. */
export function minutesFrom(dayStart: string, instant: string): number {
  return Math.round((Date.parse(instant) - Date.parse(dayStart)) / 60_000)
}

/** "10:40" in the person's time zone and the UI language. */
export function formatTime(instant: string | Date, timeZone: string, locale: string): string {
  return new Intl.DateTimeFormat(locale, { timeZone, hour: 'numeric', minute: '2-digit', hourCycle: 'h23' }).format(
    typeof instant === 'string' ? new Date(instant) : instant,
  )
}

/**
 * When something is due, as seen from a day (an instant on it, such as the block's start): "10:00" on that day, "Fri 10:00"
 * within a week of it either way, "4 Dec" further off. Without the day, "due 10:00" on a Thursday reads as overdue when
 * it means Friday. Given now, a time already gone is "Mon 7 Dec" whatever the day: a bare "Mon 16:24" reads as next Monday.
 */
export function formatDue(due: string, day: string, timeZone: string, locale: string, now?: string | Date): string {
  if (now !== undefined && Date.parse(due) < new Date(now).getTime()) {
    return new Intl.DateTimeFormat(locale, { timeZone, weekday: 'short', day: 'numeric', month: 'short' }).format(new Date(due))
  }
  const dueDate = todayIn(timeZone, new Date(due))
  const dayDate = todayIn(timeZone, new Date(day))
  if (dueDate === dayDate) return formatTime(due, timeZone, locale)
  const apart = Math.abs(Date.parse(`${dueDate}T00:00:00Z`) - Date.parse(`${dayDate}T00:00:00Z`)) / 86_400_000
  const options: Intl.DateTimeFormatOptions =
    apart < 7 ? { timeZone, weekday: 'short', hour: 'numeric', minute: '2-digit', hourCycle: 'h23' } : { timeZone, day: 'numeric', month: 'short' }
  return new Intl.DateTimeFormat(locale, options).format(new Date(due))
}

/** "Thursday 3 December" for a yyyy-MM-dd date. */
export function formatDay(date: string, locale: string): string {
  return new Intl.DateTimeFormat(locale, { weekday: 'long', day: 'numeric', month: 'long', timeZone: 'UTC' }).format(new Date(`${date}T00:00:00Z`))
}

/** yyyy-MM-dd plus some days. */
export function addDays(date: string, days: number): string {
  const d = new Date(`${date}T00:00:00Z`)
  d.setUTCDate(d.getUTCDate() + days)
  return d.toISOString().slice(0, 10)
}

/** Today's yyyy-MM-dd in a time zone. */
export function todayIn(timeZone: string, now: Date = new Date()): string {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(now)
  return parts
}

/** "1 hr 30 min" style, in the UI language. */
export function formatMinutes(minutes: number, locale: string): string {
  const unit = (value: number, name: 'minute' | 'hour') =>
    new Intl.NumberFormat(locale, { style: 'unit', unit: name, unitDisplay: 'short' }).format(value)
  const m = Math.max(0, Math.round(minutes))
  if (m < 60) return unit(m, 'minute')
  const hours = Math.floor(m / 60)
  const rest = m % 60
  return rest === 0 ? unit(hours, 'hour') : new Intl.ListFormat(locale, { style: 'narrow', type: 'unit' }).format([unit(hours, 'hour'), unit(rest, 'minute')])
}
