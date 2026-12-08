import type { LocationQuery, LocationQueryRaw } from 'vue-router'

/** Today's two modes (design: D · Today only): the day's plan, or the week's. */
export type TodayMode = 'day' | 'week'

/** The mode a Today link asks for: ?view=week, else the day. */
export function todayMode(query: LocationQuery): TodayMode {
  return query.view === 'week' ? 'week' : 'day'
}

/**
 * The query for switching mode, so the link stays shareable: the day is ?date=, the week is ?view=week&start=. The
 * date carries over as the week's start and back; everything else (an open task, the attention drawer) is dropped
 * except the drawer, which belongs to Today in either mode.
 */
export function modeQuery(query: LocationQuery, mode: TodayMode): LocationQueryRaw {
  const keep: LocationQueryRaw = typeof query.attention === 'string' ? { attention: query.attention } : {}
  if (mode === 'week') {
    const start = typeof query.date === 'string' ? query.date : undefined
    return { ...keep, view: 'week', ...(start ? { start } : {}) }
  }
  const date = typeof query.start === 'string' ? query.start : undefined
  return { ...keep, ...(date ? { date } : {}) }
}
