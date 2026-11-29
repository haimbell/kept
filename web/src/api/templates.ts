import { query, request } from './http'
import type { ConstantView, Weekday } from './member'
import type { Policy, PolicyFields } from './policies'

/** A ready-made response policy. Adding it makes an ordinary policy; applied: one from it exists now. */
export interface PolicyTemplate {
  key: string
  name: string
  description: string
  fields: PolicyFields
  applied: boolean
}

/**
 * Which of a person's working days a suggestion falls on, counted in their own week: picks are positions in it (0 its
 * first day, -1 its last), null every working day; exceptLast every working day but the last.
 */
export interface DayPattern {
  picks: number[] | null
  exceptLast: boolean
}

/** A personal constant Kept offers as a one-tap suggestion. Times are "HH:mm". days: on the caller's own working week. */
export interface ConstantTemplate {
  key: string
  name: string
  durationMinutes: number
  days: Weekday[]
  dayPattern?: DayPattern
  windowStart: string | null
  windowEnd: string | null
}

/** A department's starting point: healthy range and why, usual recurring work, constant suggestions, fitting policies (keys). */
export interface TeamTemplate {
  key: string
  name: string
  description: string
  targetMin: number
  targetMax: number
  targetNote: string
  /** Offered to tick, never added by itself. Client check-ins only appear with a CRM connected. */
  recurring: { title: string; minHours: number; maxHours: number; note?: string | null }[]
  constants: ConstantTemplate[]
  policies: string[]
}

export interface Templates {
  policies: PolicyTemplate[]
  teams: TeamTemplate[]
  constants: ConstantTemplate[]
}

/** teamId: the team whose range to set; leave it out for the organisation's. recurring: add the work to your own week. */
export interface ApplyTeamTemplate {
  teamId?: string
  recurring: boolean
  policies: boolean
}

/** lang: the UI language, so the catalog matches the screen even before the person's setting is saved. */
export const templatesApi = {
  list: (lang?: string) => request<Templates>('GET', `/api/templates${query({ lang })}`),
  addPolicy: (key: string, lang?: string) => request<Policy>('POST', `/api/templates/policies/${key}${query({ lang })}`),
  applyTeam: (key: string, body: ApplyTeamTemplate, lang?: string) => request<void>('POST', `/api/templates/teams/${key}/apply${query({ lang })}`, body),
  addConstant: (key: string, lang?: string) => request<ConstantView>('POST', `/api/templates/constants/${key}${query({ lang })}`),
}

const squash = (s: string) => s.toLocaleLowerCase().replace(/[^\p{L}\p{N}]/gu, '')

/** The team template a team's name suggests ("Customer Success", "Sales EMEA", "תמיכה"), else null. */
export function templateForTeam(teamName: string, teams: TeamTemplate[]): TeamTemplate | null {
  const name = squash(teamName)
  if (!name) return null
  return teams.find((t) => name.includes(squash(t.name)) || name.includes(squash(t.key))) ?? null
}
