import { request } from './http'
import type { Weekday } from './member'
import type { PolicyFields } from './policies'

/** A constant a team template suggests (stand-up, lunch…), added with POST /api/templates/constants/{key}. */
export interface ConstantTemplate {
  key: string
  name: string
  durationMinutes: number
  days: Weekday[]
  /** "HH:mm" or null. */
  windowStart: string | null
  windowEnd: string | null
}

export interface PolicyTemplate {
  key: string
  name: string
  description: string
  fields: PolicyFields
  applied: boolean
}

export interface TeamTemplate {
  key: string
  name: string
  description: string
  targetMin: number
  targetMax: number
  targetNote: string
  recurring: { title: string; minHours: number; maxHours: number }[]
  constants: ConstantTemplate[]
  policies: string[]
}

export interface TemplatesResponse {
  policies: PolicyTemplate[]
  teams: TeamTemplate[]
  constants: ConstantTemplate[]
}

export interface ApplyTeamTemplate {
  teamId?: string
  recurring: boolean
  policies: boolean
}

export const templatesApi = {
  list: () => request<TemplatesResponse>('GET', '/api/templates'),
  applyTeam: (key: string, body: ApplyTeamTemplate) => request<void>('POST', `/api/templates/teams/${encodeURIComponent(key)}/apply`, body),
  addConstant: (key: string) => request<ConstantTemplate>('POST', `/api/templates/constants/${encodeURIComponent(key)}`),
}
