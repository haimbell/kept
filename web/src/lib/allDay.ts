import type { CalendarEventView, DayView } from '../api/plan'

/** The choices for one all-day event: block the day, don't, or follow the calendar (null). */
export type BlocksChoice = boolean | null

/** An all-day event blocks the day unless it is a note. Only out of office does by default; the person can override. */
export const blocksDay = (e: CalendarEventView) => e.allDay && e.kind !== 'note'

/** The day's all-day events, those that block first, then by title. They sit above the hour grid, never in it. */
export function allDayEvents(day: Pick<DayView, 'events'>): CalendarEventView[] {
  return day.events.filter((e) => e.allDay).sort((a, b) => Number(blocksDay(b)) - Number(blocksDay(a)) || a.title.localeCompare(b.title))
}

/** The first all-day event that blocks the day, if any: the reason a day has no free time. */
export const dayOff = (day: Pick<DayView, 'events'>) => allDayEvents(day).find(blocksDay) ?? null

/** What picking `choice` sends, or undefined when it changes nothing (it is already the person's own choice). */
export function blocksRequest(e: CalendarEventView, choice: BlocksChoice): BlocksChoice | undefined {
  return choice === e.blocksOverride ? undefined : choice
}
