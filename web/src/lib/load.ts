import type { LoadSummary, Range, Weekday } from '../api/team'

/** The status chip next to a load number: colour only once it is flagged (two weeks outside the range). */
export interface StatusChip {
  cls: '' | 'ok' | 'warn' | 'under'
  key: string
  weeks: number
}

export function statusChip(load: Pick<LoadSummary, 'status' | 'weeks' | 'flagged'>): StatusChip {
  switch (load.status) {
    case 'over':
      return load.flagged ? { cls: 'warn', key: 'team.status.overWeeks', weeks: load.weeks } : { cls: '', key: 'team.status.overNow', weeks: 1 }
    case 'under':
      return load.flagged ? { cls: 'under', key: 'team.status.underWeeks', weeks: load.weeks } : { cls: '', key: 'team.status.underNow', weeks: 1 }
    case 'inRange':
      return { cls: 'ok', key: 'team.status.inRange', weeks: load.weeks }
    default:
      return { cls: '', key: 'team.status.unknown', weeks: 0 }
  }
}

/** The scale of a range bar: 0–100%, stretched when someone is past 100%. */
export function scaleMax(percent: number | null, range: Pick<Range, 'maxPercent'> | null): number {
  return Math.min(150, Math.max(100, percent ?? 0, range?.maxPercent ?? 0))
}

/** Where the healthy band and the pin sit on the bar, as percentages of its length (logical, so RTL mirrors). */
export function rangeBar(percent: number | null, range: Pick<Range, 'minPercent' | 'maxPercent'> | null) {
  const max = scaleMax(percent, range)
  const at = (v: number) => `${Math.round((Math.min(max, Math.max(0, v)) / max) * 1000) / 10}%`
  return {
    band: range ? { insetInlineStart: at(range.minPercent), inlineSize: at(range.maxPercent - range.minPercent) } : null,
    pin: percent === null ? null : { insetInlineStart: at(percent) },
  }
}

/** A day's bar: filled to its load (capped at full), hot past the top of the range. */
export function dayBar(percent: number | null, range: Pick<Range, 'maxPercent'> | null) {
  return { height: `${Math.min(100, Math.max(0, percent ?? 0))}%`, hot: percent !== null && range !== null && percent > range.maxPercent }
}

/**
 * The number of the week starting on <weekStart>, whichever day weeks start on: the ISO week of its middle day, so a
 * Sunday-to-Saturday week gets the number of the Monday-to-Sunday week it mostly shares.
 */
export function weekNumber(weekStart: string): number {
  const d = new Date(`${weekStart}T00:00:00Z`)
  d.setUTCDate(d.getUTCDate() + 3)
  return isoWeek(d.toISOString().slice(0, 10))
}

/** ISO week number of a yyyy-MM-dd date (the week of its Thursday). */
export function isoWeek(date: string): number {
  const d = new Date(`${date}T00:00:00Z`)
  d.setUTCDate(d.getUTCDate() - ((d.getUTCDay() + 6) % 7) + 3)
  const jan4 = new Date(Date.UTC(d.getUTCFullYear(), 0, 4))
  const days = (d.getTime() - jan4.getTime()) / 86_400_000
  return 1 + Math.round((days - 3 + ((jan4.getUTCDay() + 6) % 7)) / 7)
}

const order: Weekday[] = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday']
// 2024-01-01 was a Monday: a fixed date per weekday, for localised names.
const sample = (day: Weekday) => new Date(Date.UTC(2024, 0, 1 + order.indexOf(day)))

export function weekdayName(day: Weekday, locale: string, width: 'short' | 'long' = 'short'): string {
  return new Intl.DateTimeFormat(locale, { weekday: width, timeZone: 'UTC' }).format(sample(day))
}

/** "Mon–Fri, 9:00–17:00" when every day has the same hours and the days run on; otherwise each day listed. */
export function workingSummary(periods: { day: Weekday; start: string; end: string }[], locale: string): string {
  if (periods.length === 0) return ''
  const hhmm = (t: string) => {
    const [h, m] = t.split(':')
    return `${Number(h)}:${m}`
  }
  const days = [...new Set(periods.map((p) => p.day))].sort((a, b) => order.indexOf(a) - order.indexOf(b))
  const same = periods.length === days.length && periods.every((p) => p.start === periods[0]!.start && p.end === periods[0]!.end)
  // One run of days, also across the end of the week (Sun–Thu where the week starts on Monday): start where the day
  // before isn't worked.
  const at = (d: Weekday) => order.indexOf(d)
  const starts = days.filter((d) => !days.includes(order[(at(d) + order.length - 1) % order.length]!))
  const consecutive = days.length === order.length || starts.length === 1
  if (same && consecutive && starts.length === 1) {
    const first = at(starts[0]!)
    days.sort((a, b) => ((at(a) - first + order.length) % order.length) - ((at(b) - first + order.length) % order.length))
  }
  if (same && consecutive) {
    const span = days.length === 1 ? weekdayName(days[0]!, locale) : `${weekdayName(days[0]!, locale)}–${weekdayName(days[days.length - 1]!, locale)}`
    return `${span}, ${hhmm(periods[0]!.start)}–${hhmm(periods[0]!.end)}`
  }
  return periods
    .slice()
    .sort((a, b) => order.indexOf(a.day) - order.indexOf(b.day) || a.start.localeCompare(b.start))
    .map((p) => `${weekdayName(p.day, locale)} ${hhmm(p.start)}–${hhmm(p.end)}`)
    .join(' · ')
}

/** Whole percent, or "–" when there is nothing to measure. */
export function percent(value: number | null, locale: string): string {
  return value === null ? '–' : new Intl.NumberFormat(locale, { style: 'percent', maximumFractionDigits: 0 }).format(value / 100)
}
