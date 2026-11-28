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
