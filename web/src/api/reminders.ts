import { request } from './http'

/**
 * Reminder levels: how persistently Kept reminds people about tasks waiting for their reply. Admins edit them;
 * managers set a person's level and see what is waiting for each member on Team. A person sees their own level read-only (in GET /api/notifications).
 */

export type ShippedLevel = 'gentle' | 'firm' | 'relentless'

export interface ReminderLevel {
  id: string
  /** A level Kept shipped: its name is translated while name is null. */
  key: ShippedLevel | null
  name: string | null
  intervalMinutes: number
  atBlockEnd: boolean
  bySlack: boolean
  isDefault: boolean
  /** People with this level set (not counting those who simply follow the default). */
  people: number
}

export interface ReminderLevelInput {
  name: string | null
  intervalMinutes: number
  atBlockEnd: boolean
  bySlack: boolean
  isDefault: boolean
}

export interface PersonReminderLevel {
  userId: string
  /** Null: follows the org's default. */
  levelId: string | null
  effectiveLevelId: string
}

export interface WaitingTask {
  taskId: string
  title: string
  from: string | null
  waitingSince: string
  reminders: number
  lastRemindedAt: string | null
  seenAt: string | null
  targetAt: string | null
  deadlineAt: string | null
}

export interface WaitingPerson {
  userId: string
  name: string
  levelId: string
  levelIsDefault: boolean
  waiting: WaitingTask[]
}

export interface CantByThen {
  taskId: string
  title: string
  userId: string
  person: string
  reason: string | null
  at: string
}

export interface TeamWaiting {
  people: WaitingPerson[]
  cantByThen: CantByThen[]
  levels: ReminderLevel[]
}

/** Shortest and longest interval the server accepts, in minutes. */
export const minIntervalMinutes = 15
export const maxIntervalMinutes = 7 * 24 * 60

export const remindersApi = {
  levels: () => request<ReminderLevel[]>('GET', '/api/reminder-levels'),
  create: (body: ReminderLevelInput) => request<ReminderLevel>('POST', '/api/reminder-levels', body),
  update: (id: string, body: ReminderLevelInput) => request<ReminderLevel>('PUT', `/api/reminder-levels/${id}`, body),
  remove: (id: string) => request<void>('DELETE', `/api/reminder-levels/${id}`),
  person: (userId: string) => request<PersonReminderLevel>('GET', `/api/people/${userId}/reminder-level`),
  setPerson: (userId: string, levelId: string | null) => request<PersonReminderLevel>('PUT', `/api/people/${userId}/reminder-level`, { levelId }),
  teamWaiting: (teamId: string) => request<TeamWaiting>('GET', `/api/teams/${teamId}/waiting`),
}
