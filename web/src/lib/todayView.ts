import type { LocationQuery, LocationQueryRaw } from 'vue-router'

/** Today's modes (design: D · Today only, TasksTable): the day's plan, the week's, or all your work as a table. */
export type TodayMode = 'day' | 'week' | 'all'

/** The mode a Today link asks for: ?view=week or ?view=all, else the day. */
export function todayMode(query: LocationQuery): TodayMode {
  return query.view === 'week' || query.view === 'all' ? query.view : 'day'
}

/**
 * The query for switching mode, so the link stays shareable: the day is ?date=, the week is ?view=week&start=. The
 * date carries over as the week's start and back (All work has no date); everything else (an open task, the attention drawer) is dropped
 * except the drawer, which belongs to Today in either mode.
 */
export function modeQuery(query: LocationQuery, mode: TodayMode): LocationQueryRaw {
  const keep: LocationQueryRaw = typeof query.attention === 'string' ? { attention: query.attention } : {}
  if (mode === 'all') return { ...keep, view: 'all' }
  if (mode === 'week') {
    const start = typeof query.date === 'string' ? query.date : undefined
    return { ...keep, view: 'week', ...(start ? { start } : {}) }
  }
  const date = typeof query.start === 'string' ? query.start : undefined
  return { ...keep, ...(date ? { date } : {}) }
}
