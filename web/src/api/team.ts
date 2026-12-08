import { query, request } from './http'
import type { Span, WeekView } from './plan'
import type { Localized } from './sources'

/** The manager screens: teams, people, capacity targets, team load, a person's week and history, unassigned missions. */

export type Access = 'member' | 'manager' | 'admin'
export type TargetScope = 'organisation' | 'team' | 'role' | 'person'
export type LoadStatus = 'unknown' | 'under' | 'inRange' | 'over'

export interface Named {
  id: string
  name: string
}

export interface PersonRef extends Named {
  jobRole: string | null
}

export interface Team extends Named {
  managerId: string | null
  managerName: string | null
  members: PersonRef[]
}

export interface Person extends Named {
  email: string
  jobRole: string | null
  access: Access
  teamIds: string[]
  /** Null: they haven't signed in yet, so their invite is still out. */
  lastActiveAt: string | null
  /** The country an admin set for public holidays (ISO code); null: their time zone's. */
  country?: string | null
  /** The country whose public holidays they get; null: Kept can't tell from their time zone. */
  countryInUse?: string | null
  /** Their IANA time zone: their working hours and days are in it. */
  timeZone?: string
}

/** An invite: emailed when the install can send email; the link always, to pass on another way. */
export interface Invite {
  emailed: boolean
  /** Why it wasn't emailed: no SMTP on this install, or the mail server refused it. */
  problem: 'not-configured' | 'failed' | null
  link: string
  expiresAt: string
}

export interface Range {
  minPercent: number
  maxPercent: number
  from: TargetScope
  fromLabel: string
  until: string | null
}

export interface LoadSummary {
  percent: number | null
  workMinutes: number
  availableMinutes: number
  constantMinutes: number
  range: Range | null
  status: LoadStatus
  weeks: number
  flagged: boolean
}

export interface DayLoad {
  date: string
  percent: number | null
  workMinutes: number
  availableMinutes: number
  off: boolean
}

export interface Connected {
  mailbox: boolean
  calendar: boolean
}

/** Whether Kept's notifications reach someone: on a working device, none turned on yet, or every device's recent pushes failing. */
export type PushReach = 'reachable' | 'noDevice' | 'failing'

export interface MemberLoad {
  userId: string
  name: string
  jobRole: string | null
  partTime: boolean
  load: LoadSummary
  days: DayLoad[]
  pastWindow: number
  silentSlips: number
  connected: Connected
  push: PushReach
  /** Everyone only: the teams they're on, of the ones you manage (empty: on no team). */
  teams?: string[] | null
}

export interface Moved {
  userId: string
  person: string
  taskId: string | null
  title: string
  from: string | null
  to: string | null
  reason: string | null
  at: string
}

export interface Mission {
  id: string
  title: string
  createdAt: string
  targetAt: string | null
  deadlineAt: string | null
  pastHalfWindow: boolean
  source: 'email' | 'webhook' | 'slack' | null
}

export interface ClientEmails {
  total: number
  withinDeadline: number
  tiers: { tier: string; total: number; withinDeadline: number }[]
}

export interface TeamLoad {
  /** Null for Everyone (team "all"). */
  team: Named | null
  teams: Named[]
  weekStart: string
  days: string[]
  members: MemberLoad[]
  stats: { unassignedThisWeek: number; unassignedLastWeek: number; movedPastWindow: number; silentSlips: number; clientEmails: ClientEmails | null }
  moved: Moved[]
  unassigned: Mission[]
}

export interface Candidate {
  userId: string
  name: string
  fits: boolean
  start: string | null
  loadPercent: number | null
}

export interface Suggestion {
  taskId: string
  suggested: string | null
  candidates: Candidate[]
}

export type Horizon = 'today' | 'thisWeek' | 'whenThereIsRoom'

/**
 * Their week in the shape of their own (/api/week), as you may see it: their tasks as they see them, meetings, private
 * work and busy constants as untitled busy time, leave without its reason, constants only as room per day (rooms).
 */
export interface PersonPlan {
  week: WeekView
  /** Tasks you gave them. */
  fromYou: string[]
  /** Tasks moved past their window lately. */
  pastWindow: string[]
  rooms: Record<string, KnownRoom[]>
}

export interface Priority {
  taskId: string
  horizon: Horizon
  rank: number
}

/** task: their work by name (fromYou when you gave it); busy: meetings, private work, constants shown as busy; off: leave; free. Constants are never placed in time. */
export interface ManagerItem extends Span {
  kind: 'task' | 'busy' | 'off' | 'free'
  title: string | null
  taskId: string | null
  fromYou: boolean
}

export interface KnownRoom {
  name: string | null
  minutes: number
  setByManager: boolean
}

export interface ManagerDay {
  date: string
  dayStart: string
  dayEnd: string
  workingHours: Span[]
  items: ManagerItem[]
  constants: KnownRoom[]
  load: DayLoad
}

export type Weekday = 'sunday' | 'monday' | 'tuesday' | 'wednesday' | 'thursday' | 'friday' | 'saturday'

export interface PersonWeek {
  /** country: where they work from (their public holidays); null when their time zone doesn't say. */
  person: { id: string; name: string; jobRole: string | null; workingHours: { day: Weekday; start: string; end: string }[]; connected: Connected; teams: Named[]; country?: string | null }
  weekStart: string
  timeZone: string
  days: ManagerDay[]
  knownRoomMinutes: number
  load: LoadSummary
}

/**
 * An app they connected: a source Kept reads for them, or a chatbot that reaches Kept for them. A source's health: ok,
 * waiting (no sync yet), failing (its last sync failed) or reconnect (its sign-in ended). lastSyncAt is a chatbot's last call.
 */
export interface PersonApp {
  kind: 'source' | 'chatbot'
  provider: string
  name: Localized
  icon: string
  connectedAt: string
  lastSyncAt: string | null
  health: 'ok' | 'waiting' | 'failing' | 'reconnect' | null
  sample: boolean
}

/** An admin's look at someone today: their day (same privacy as the week), their apps and when they were last active. */
export interface PersonToday {
  id: string
  name: string
  timeZone: string
  lastActiveAt: string | null
  apps: PersonApp[]
  day: ManagerDay
}

export type CommitmentState = 'open' | 'kept' | 'missed' | 'renegotiated'

export interface PersonHistory {
  weeks: { weekStart: string; percent: number | null; minPercent: number | null; maxPercent: number | null; status: LoadStatus }[]
  commitments: {
    kept: number
    missed: number
    renegotiated: number
    open: number
    recent: { taskId: string; title: string; dueAt: string; state: CommitmentState; closedAt: string | null }[]
  }
  moved: Moved[]
  estimateRatio: number | null
  clientEmails: ClientEmails | null
}

/** A stretch of leave or holidays (never the reason): first and last local dates; wholeDays false when it starts or ends mid-day. */
export interface TimeOff {
  from: string
  to: string
  start: string
  end: string
  wholeDays: boolean
  /** calendar: from their own calendar, no reason given. publicHoliday: Kept's, named; it wins over the calendar that day. */
  source?: 'calendar' | 'publicHoliday'
  name?: string | null
  /** The public holiday's country (ISO code). */
  country?: string | null
}

export interface PersonTimeOff {
  from: string
  to: string
  timeZone: string
  periods: TimeOff[]
}

/** One of their tasks found by title: never private work. nextStart/nextEnd: the next planned block of open work, null when not placed. */
export interface PersonTask {
  taskId: string
  title: string
  status: 'open' | 'done' | 'dropped'
  horizon: Horizon
  fromYou: boolean
  nextStart: string | null
  nextEnd: string | null
  deadlineAt: string | null
  completedAt: string | null
}

export interface Target {
  id: string
  scope: TargetScope
  teamId: string | null
  role: string | null
  userId: string | null
  appliesTo: string
  people: string[]
  minPercent: number
  maxPercent: number
  until: string | null
  note: string | null
  canEdit: boolean
}

export interface Targets {
  orgName: string
  targets: Target[]
  inheriting: { userId: string; name: string; jobRole: string | null; range: Range | null; canSet: boolean }[]
  roles: string[]
  teams: Named[]
}

export interface NewTarget {
  scope: TargetScope
  teamId?: string
  role?: string
  userId?: string
  minPercent: number
  maxPercent: number
  until?: string | null
  note?: string | null
}

export const teamApi = {
  teams: () => request<Team[]>('GET', '/api/teams'),
  createTeam: (name: string, managerId: string | null) => request<Team>('POST', '/api/teams', { name, managerId }),
  updateTeam: (id: string, name: string, managerId: string | null) => request<Team>('PUT', `/api/teams/${id}`, { name, managerId }),
  deleteTeam: (id: string) => request<void>('DELETE', `/api/teams/${id}`),
  setMembers: (id: string, userIds: string[]) => request<Team>('PUT', `/api/teams/${id}/members`, { userIds }),

  people: () => request<Person[]>('GET', '/api/people'),
  /** Adds them and sends their invite: an email with a sign-in link when this install can send email, the link either way. */
  addPerson: (body: { displayName: string; email: string; jobRole?: string | null; access: Access }) =>
    request<{ person: Person; invite: Invite }>('POST', '/api/people', body),
  /** A new invite for someone who hasn't signed in yet; their last link stops working. */
  invite: (id: string) => request<Invite>('POST', `/api/people/${id}/invite`),
  updatePerson: (id: string, body: { jobRole: string | null; access?: Access }) => request<Person>('PUT', `/api/people/${id}`, body),
  setTimeZone: (id: string, timeZone: string) => request<Person>('PUT', `/api/people/${id}/time-zone`, { timeZone }),
  resetPassword: (id: string) => request<{ temporaryPassword: string }>('POST', `/api/people/${id}/reset-password`),

  /** teamId is a team's id, or "all" for everyone you manage. */
  load: (teamId: string, start?: string) => request<TeamLoad>('GET', `/api/teams/${teamId}/load${query({ start })}`),
  suggest: (teamId: string, taskId: string) => request<Suggestion>('GET', `/api/teams/${teamId}/missions/${taskId}/suggest`),
  assign: (teamId: string, taskId: string, userId: string) => request<void>('POST', `/api/teams/${teamId}/missions/${taskId}/assign`, { userId }),

  week: (userId: string, start?: string) => request<PersonWeek>('GET', `/api/people/${userId}/week${query({ start })}`),
  /** Horizon and rank of work you gave them (Person screen); anything else is 404. Saving pins the rank and replans their week. */
  priority: (userId: string, taskId: string) => request<Priority>('GET', `/api/people/${userId}/tasks/${taskId}/priority`),
  setPriority: (userId: string, taskId: string, body: { horizon: Horizon; rank: number }) =>
    request<Priority>('PUT', `/api/people/${userId}/tasks/${taskId}/priority`, body),
  /** Admins only. */
  plan: (userId: string, start?: string) => request<PersonPlan>('GET', `/api/people/${userId}/plan${query({ start })}`),
  today: (userId: string) => request<PersonToday>('GET', `/api/people/${userId}/today`),
  history: (userId: string, weeks?: number) => request<PersonHistory>('GET', `/api/people/${userId}/history${query({ weeks })}`),
  /** Their leave and holidays, 3 months back to 6 ahead, as dates only. */
  timeOff: (userId: string) => request<PersonTimeOff>('GET', `/api/people/${userId}/time-off`),
  /** Their tasks by title, any week and source; never private work. */
  findTasks: (userId: string, q: string) => request<PersonTask[]>('GET', `/api/people/${userId}/tasks${query({ q })}`),

  targets: () => request<Targets>('GET', '/api/targets'),
  createTarget: (body: NewTarget) => request<{ id: string }>('POST', '/api/targets', body),
  updateTarget: (id: string, body: { minPercent: number; maxPercent: number; until?: string | null; note?: string | null }) =>
    request<void>('PUT', `/api/targets/${id}`, body),
  deleteTarget: (id: string) => request<void>('DELETE', `/api/targets/${id}`),
}
