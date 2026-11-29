import { request } from './http'
import type { CurrentUser } from './auth'
import type { Weekday } from './member'

export interface SetupRequest {
  orgName: string
  mode: 'organisation' | 'solo'
  displayName: string
  email: string
  password: string
  language: string
  timeZone: string
}

/** The setup wizard's steps after the account, in order (the server's SetupProgressModule.Steps). */
export type SetupStep = 'week' | 'connect' | 'ai' | 'chatbot' | 'start'

/** Where the person is in the wizard; completedAt null means the app still sends them into it. */
export interface SetupProgress {
  step: SetupStep | null
  /** The team template key picked on "Your team & week". */
  template: string | null
  completedAt: string | null
}

export interface RecurringRange {
  title: string
  minHours: number
  maxHours: number
  /** What it is for, so its block on the plan says something. */
  note?: string | null
}

/** "Your week" (GET/PUT /api/setup/week). */
export interface SetupWeek {
  days: Weekday[]
  /** "09:00". */
  start: string
  end: string
  timeZone: string
  language: string
  recurring: RecurringRange[]
}

/** GET /api/setup/week: isDefault while the person hasn't saved their own days and hours yet. */
export interface SetupWeekView extends SetupWeek {
  isDefault?: boolean
}

/** The team setup made for an admin's own team (an organisation only). */
export interface SetupTeam {
  id: string
  name: string
}

/** PUT /api/setup/team: name blank uses the template's team name. */
export interface SaveSetupTeam {
  template: string
  name: string | null
  policies: boolean
}

export const setupApi = {
  status: () => request<{ needsSetup: boolean }>('GET', '/api/setup'),
  setup: (body: SetupRequest) => request<CurrentUser>('POST', '/api/setup', body),
  week: () => request<SetupWeekView>('GET', '/api/setup/week'),
  saveWeek: (body: SetupWeek) => request<void>('PUT', '/api/setup/week', body),
  team: () => request<{ team: SetupTeam | null }>('GET', '/api/setup/team'),
  saveTeam: (body: SaveSetupTeam) => request<SetupTeam>('PUT', '/api/setup/team', body),
  progress: () => request<SetupProgress>('GET', '/api/setup/progress'),
  saveProgress: (body: { step?: SetupStep; template?: string; done?: boolean }) => request<SetupProgress>('PUT', '/api/setup/progress', body),
}
