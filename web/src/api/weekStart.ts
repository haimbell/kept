import type { Weekday } from './member'
import { request } from './http'

/**
 * Where the week starts, at two levels: the organisation's (an admin sets it; everyone's default) and the person's
 * own, for someone working where the week starts on another day. Week mode, Team and weekly load all follow it.
 */
export interface WeekStart {
  /** The person's own choice; null: the organisation's. */
  mine: Weekday | null
  /** The admin's choice; null: the company week's first working day. */
  organisation: Weekday | null
  /** The company week's first working day: the organisation's day while no admin picked one. */
  organisationDefault: Weekday
  organisationInUse: Weekday
  inUse: Weekday
}

export const weekStartApi = {
  get: () => request<WeekStart>('GET', '/api/week-start'),
  setMine: (day: Weekday | null) => request<WeekStart>('PUT', '/api/week-start', { day }),
  setOrganisation: (day: Weekday | null) => request<WeekStart>('PUT', '/api/admin/week-start', { day }),
}
